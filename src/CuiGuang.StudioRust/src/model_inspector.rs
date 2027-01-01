//! Model inspection never imports an object into the current scene. An isolated
//! worker owns the source conversion, the preview actor and non-destructive export.
use super::*;
use serde::Deserialize;
use std::{
    collections::HashMap,
    io::{self, Read},
    path::Path,
    sync::{Arc, Weak, mpsc},
    time::Instant,
};

#[derive(Deserialize)]
pub(crate) struct Clip {
    pub name: String,
    pub duration: f32,
    pub channels: u32,
    fps: Option<u32>,
}

#[derive(Deserialize)]
pub(crate) struct Shape {
    pub name: String,
    pub meshes: Vec<usize>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct Cost {
    pub faces: u64,
    pub batches: u64,
    pub mesh_bytes: u64,
    pub skin_vertices: u64,
    pub second_set: u64,
    pub image_bytes: u64,
    pub texture_bytes: u64,
    pub largest: u32,
    pub unknown_images: u32,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct Sample {
    pub draws: u32,
    pub faces: u32,
    pub gpu_skin: u32,
    pub ms: f64,
    pub software: bool,
}

#[derive(Deserialize)]
pub(crate) struct Details {
    pub cost: Option<Cost>,
    pub meshes: Vec<String>,
    pub vertices: u32,
    pub triangles: u32,
    pub nodes: u32,
    pub skins: u32,
    pub bones: Vec<String>,
    pub materials: Vec<String>,
    pub textures: u32,
    pub fps: u32,
    pub clips: Vec<Clip>,
    #[serde(default)]
    pub shapes: Vec<Shape>,
    #[serde(default)]
    pub rig: String,
    #[serde(default, rename = "motionSource")]
    pub motion_source: String,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum RigRole {
    SourceOnly,
    Target,
}

impl Details {
    pub fn rig_role(&self, path: &Path) -> Result<RigRole, &'static str> {
        if path
            .extension()
            .is_some_and(|ext| ext.eq_ignore_ascii_case("obj"))
        {
            return Err(
                "OBJ 不包含骨架或动画。请选择带骨架或节点层级的 CGMODEL、FBX、GLB 或 glTF。",
            );
        }
        // A static skinned character is a valid destination. Rigid animation
        // can also use a hierarchy of ordinary nodes without a glTF skin.
        if self.nodes < 2
            && self.skins == 0
            && self.bones.is_empty()
            && !self.clips.iter().any(|clip| clip.channels > 0)
        {
            return Err("此模型没有可映射的骨骼或节点。请先绑定骨架，或选择带节点层级的模型。");
        }
        Ok(if self.meshes.is_empty() {
            RigRole::SourceOnly
        } else {
            RigRole::Target
        })
    }

    pub fn rig_label(&self) -> &str {
        match self.rig.as_str() {
            "Humanoid" => "人形 (Humanoid)",
            "Generic" => "通用 (Generic)",
            "" => "未配置",
            other => other,
        }
    }
}

#[derive(Deserialize)]
pub(crate) struct Info {
    pub details: Details,
    #[serde(default)]
    pub settings: Settings,
    pub preset: Option<Settings>,
    #[serde(default)]
    pub issues: Vec<String>,
    pub size: u64,
    stamp: String,
    dependencies: Option<Vec<PathBuf>>,
}

#[derive(Clone, Copy, PartialEq, Deserialize, serde::Serialize)]
pub(crate) struct Settings {
    pub scale: f32,
    pub axis: usize,
    pub collider: usize,
    pub normals: bool,
    pub tangents: bool,
    pub compact: bool,
    pub lod: usize,
}

impl Default for Settings {
    fn default() -> Self {
        Self {
            scale: 1.,
            axis: 0,
            collider: 0,
            normals: false,
            tangents: false,
            compact: false,
            lod: 1,
        }
    }
}

impl Settings {
    pub fn preset(self, collider: usize, lod: usize, obj: bool) -> Self {
        Self {
            scale: self.scale,
            axis: self.axis,
            collider,
            lod,
            compact: !obj,
            ..Self::default()
        }
    }

    pub fn compatible(mut self, obj: bool) -> Self {
        if obj {
            self.compact = false;
            self.normals = false;
            self.tangents = false;
        }
        self
    }
}

#[derive(Clone, Copy, Default, Eq, PartialEq, serde::Serialize)]
pub(crate) struct View {
    pub yaw: i32,
    pub pitch: i32,
    pub zoom: i32,
    pub light: usize,
}

#[derive(Clone, serde::Serialize)]
pub(crate) struct Part {
    pub kind: &'static str,
    pub index: usize,
    pub name: String,
    stamp: String,
}

impl Part {
    pub fn can_drag(&self) -> bool {
        matches!(self.kind, "clip" | "mesh" | "material" | "bone")
    }
}

impl Info {
    pub fn large(&self) -> bool {
        self.size >= 16 * 1024 * 1024
            || self.details.triangles >= 250_000
            || self.details.vertices >= 500_000
            || self
                .details
                .cost
                .as_ref()
                .is_some_and(|c| c.texture_bytes >= 128 * 1024 * 1024 || c.faces >= 250_000)
    }

    pub fn parts(&self) -> usize {
        let d = &self.details;
        d.clips.len() + d.meshes.len() + d.materials.len() + d.shapes.len() + d.bones.len()
    }

    pub fn part(&self, mut index: usize) -> Option<Part> {
        let d = &self.details;
        let part = |kind, index, name: &str| Part {
            kind,
            index,
            name: name.to_owned(),
            stamp: self.stamp.clone(),
        };
        if let Some(clip) = d.clips.get(index) {
            return Some(part("clip", index, &clip.name));
        }
        index -= d.clips.len();
        for (kind, items) in [("mesh", &d.meshes), ("material", &d.materials)] {
            if let Some(name) = items.get(index) {
                return Some(part(kind, index, name));
            }
            index -= items.len();
        }
        if let Some(shape) = d.shapes.get(index) {
            return Some(part("shape", index, &shape.name));
        }
        index -= d.shapes.len();
        d.bones.get(index).map(|name| part("bone", index, name))
    }
}

struct Entry {
    generation: u64,
    _alive: Arc<()>,
    result: Option<Result<Info, String>>,
}

#[derive(Default, Debug, Clone, Copy, Eq, PartialEq)]
pub(crate) enum Tab {
    #[default]
    Model,
    Rig,
    Animation,
    Materials,
    Performance,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub(crate) enum Input {
    Name,
    Start,
    End,
}

#[derive(Clone, Copy, PartialEq)]
pub(crate) enum Track {
    Progress,
    Trim,
}

#[derive(Clone, Copy)]
enum Handle {
    Start,
    End,
    Cursor,
}

struct Drag {
    handle: Handle,
    bounds: Bounds<Pixels>,
}

pub(crate) struct Edit {
    pub clip: usize,
    pub name: String,
    pub start: String,
    pub end: String,
    pub glb: bool,
    pub fps: u32,
    pub last: u32,
    pub duration: f32,
    pub cursor: f32,
    pub playback: Option<Instant>,
    pub saved: Option<Result<PathBuf, String>>,
    pub preview_error: Option<String>,
}

impl Edit {
    fn new(clip: usize, source: &Clip, model_fps: u32) -> Self {
        let fps = source.fps.unwrap_or(model_fps);
        let frames = source.duration * fps as f32;
        // Converting frame indices through f32 seconds can overshoot even a
        // whole frame boundary, especially on longer, high-rate clips.
        let last = if (frames - frames.round()).abs() <= (frames * f32::EPSILON).max(0.0001) {
            frames.round()
        } else {
            frames.ceil()
        };
        let last = (last as u32).max(1);
        let name = source
            .name
            .chars()
            .map(|c| {
                if c.is_control() || r#"<>:"/\|?*"#.contains(c) {
                    '_'
                } else {
                    c
                }
            })
            .take(96)
            .collect::<String>();
        Self {
            clip,
            fps,
            last,
            duration: source.duration,
            cursor: 0.,
            name: format!("{}_片段", name.trim_start_matches('.')),
            start: "0".into(),
            end: last.to_string(),
            glb: false,
            playback: None,
            saved: None,
            preview_error: None,
        }
    }

    pub fn seconds(&self, frame: u32) -> f32 {
        if frame >= self.last {
            self.duration
        } else {
            (frame as f32 / self.fps as f32).min(self.duration)
        }
    }

    pub fn range(&self) -> Option<(u32, u32)> {
        let a: u32 = self.start.trim().parse().ok()?;
        let b: u32 = self.end.trim().parse().ok()?;
        (a < b && b <= self.last && self.seconds(a) < self.seconds(b)).then_some((a, b))
    }

    pub fn frame(&self) -> u32 {
        if self.cursor >= self.duration {
            self.last
        } else {
            ((self.cursor * self.fps as f32).round() as u32).min(self.last)
        }
    }

    fn drag(&mut self, handle: Handle, fraction: f32) {
        self.playback = None;
        let mut frame = (fraction.clamp(0., 1.) * self.last as f32).round() as u32;
        let (a, b) = self.range().unwrap_or((0, self.last));
        match handle {
            Handle::Start => {
                self.saved = None;
                frame = frame.min(b - 1);
                self.start = frame.to_string();
            }
            Handle::End => {
                self.saved = None;
                frame = frame.max(a + 1);
                self.end = frame.to_string();
            }
            Handle::Cursor => {}
        }
        self.cursor = self.seconds(frame);
    }

    pub fn play(&mut self, restart: bool) {
        if self.preview_error.is_none()
            && let Some((a, b)) = self.range()
        {
            if restart || self.cursor < self.seconds(a) || self.cursor >= self.seconds(b) {
                self.cursor = self.seconds(a);
            }
            self.playback = Some(Instant::now());
        }
    }

    pub fn toggle(&mut self) {
        if self.playback.take().is_none() {
            self.play(false);
        }
    }

    fn tick(&mut self, now: Instant) {
        if let (Some(last), Some((a, b))) = (self.playback, self.range()) {
            let from = self.seconds(a);
            let span = self.seconds(b) - from;
            self.cursor = from + (self.cursor - from + (now - last).as_secs_f32()).rem_euclid(span);
            self.playback = Some(now);
        }
    }
}

#[derive(Default)]
pub(crate) struct State {
    entries: HashMap<PathBuf, Entry>,
    counter: u64,
    active: Option<PathBuf>,
    explicit_clip: bool,
    part: Option<usize>,
    pending_clip: Option<usize>,
    pub tab: Tab,
    pub list: gpui::ScrollHandle,
    pub animation_scroll: gpui::ScrollHandle,
    pub edit: Option<Edit>,
    drag: Option<Drag>,
    queue: Option<mpsc::Sender<Job>>,
    pub saving: bool,
    pub draft: Option<Settings>,
    pub view: View,
    pub still_error: Option<String>,
    pub load_large: bool,
    pub platform: usize,
    pub sample: Option<Sample>,
    pub orbit: Option<Point<Pixels>>,
    drawing: bool,
    preview: Option<(Pose, Arc<gpui::RenderImage>)>,
}

impl State {
    pub fn changed(&mut self, paths: &[PathBuf]) {
        let changes = thumbnails::Changes::new(paths);
        // An inspector draft belongs to this source, not to the thumbnail cache.
        // A pending read or an older worker may lack a dependency list.
        self.entries.retain(|file, entry| {
            let inputs = entry
                .result
                .as_ref()
                .and_then(|result| result.as_ref().ok())
                .and_then(|info| info.dependencies.as_deref());
            match inputs {
                Some(paths) => !changes.touches(file) && !paths.iter().any(|p| changes.touches(p)),
                None => !changes.affected(file),
            }
        });
        if self
            .active
            .as_ref()
            .is_some_and(|p| !self.entries.contains_key(p))
        {
            self.edit = None;
            self.drag = None;
            self.explicit_clip = false;
            self.part = None;
            self.draft = None;
            self.still_error = None;
            self.load_large = false;
            self.sample = None;
        }
    }

    pub fn info(&self, path: &Path) -> Option<&Info> {
        self.entries.get(path)?.result.as_ref()?.as_ref().ok()
    }

    pub fn select_parent(&mut self) {
        self.pause();
        self.part = None;
        self.tab = Tab::Model;
        self.explicit_clip = false;
        self.pending_clip = None;
    }

    pub fn set_tab(&mut self, tab: Tab) {
        self.pause();
        self.part = None;
        self.tab = tab;
        if tab == Tab::Animation {
            self.animation_scroll.set_offset(Default::default());
            if let Some(edit) = &self.edit {
                self.list.scroll_to_item(edit.clip);
            }
            self.autoplay();
        } else {
            self.explicit_clip = false;
            self.pending_clip = None;
        }
    }

    fn autoplay(&mut self) {
        if let Some(info) = self.active.as_ref().and_then(|path| self.info(path))
            && !info.details.meshes.is_empty()
            && let Some(edit) = &mut self.edit
        {
            edit.play(false);
            // Opening Animation or choosing a clip is an explicit playback request.
            // Merely selecting a large model still leaves its preview unloaded.
            self.load_large |= edit.playback.is_some();
        }
    }

    fn select_clip(&mut self, clip: usize) {
        if self.edit.as_ref().map(|e| e.clip) != Some(clip) {
            self.reset_edit(clip);
        }
        self.set_tab(Tab::Animation);
        self.explicit_clip = true;
    }

    pub fn pause(&mut self) {
        self.drag = None;
        self.orbit = None;
        if let Some(edit) = &mut self.edit {
            edit.playback = None;
        }
    }

    pub fn set_input(&mut self, field: Input, text: String) {
        if let Some(edit) = self.edit.as_mut() {
            edit.playback = None;
            edit.saved = None;
            match field {
                Input::Name => edit.name = text,
                Input::Start => edit.start = text,
                Input::End => edit.end = text,
            }
            if let Some((a, b)) = edit.range() {
                match field {
                    Input::Name => {}
                    Input::Start => edit.cursor = edit.seconds(a),
                    Input::End => edit.cursor = edit.seconds(b),
                }
            }
        }
    }

    pub fn start_drag(&mut self, bounds: Bounds<Pixels>, x: Pixels, track: Track) {
        let Some(edit) = self.edit.as_ref() else {
            return;
        };
        if bounds.size.width <= px(0.) {
            return;
        }
        let (a, b) = edit.range().unwrap_or((0, edit.last));
        let distance = |frame: u32| {
            f32::from(x - bounds.origin.x - bounds.size.width * (frame as f32 / edit.last as f32))
                .abs()
        };
        let (left, right) = (distance(a), distance(b));
        let handle = if track == Track::Progress || left.min(right) > 8. {
            Handle::Cursor
        } else if left <= right {
            Handle::Start
        } else {
            Handle::End
        };
        self.drag = Some(Drag { handle, bounds });
        self.move_handle(x, true);
    }

    pub fn move_pointer(&mut self, position: Point<Pixels>, held: bool) -> bool {
        if let Some(previous) = self.orbit.take() {
            self.view.yaw =
                (self.view.yaw - f32::from(position.x - previous.x).round() as i32) % 360;
            self.view.pitch = (self.view.pitch + f32::from(position.y - previous.y).round() as i32)
                .clamp(-92, 75);
            self.orbit = held.then_some(position);
            return true;
        }
        self.move_handle(position.x, held)
    }

    pub fn move_handle(&mut self, x: Pixels, held: bool) -> bool {
        let Some(drag) = self.drag.take() else {
            return false;
        };
        if let Some(edit) = &mut self.edit {
            edit.drag(
                drag.handle,
                (x - drag.bounds.origin.x) / drag.bounds.size.width,
            );
            if held {
                self.drag = Some(drag);
            }
        }
        true
    }

    fn activate(&mut self, path: Option<PathBuf>) {
        if self.active != path {
            self.select_parent();
            self.active = path;
            self.edit = None;
            self.draft = None;
            self.view = View::default();
            self.still_error = None;
            self.sample = None;
            self.load_large = false;
        }
    }

    pub(crate) fn show_animation(&mut self, path: PathBuf, first_added: usize) {
        self.activate(Some(path));
        self.edit = None;
        self.set_tab(Tab::Animation);
        self.pending_clip = Some(first_added);
    }

    // The generated GLB is inspected asynchronously. Preserve the request
    // only while its asset is still selected and verify the returned index.
    fn prepare_edit(&mut self, path: &Path) {
        if self.edit.is_some() {
            return;
        }
        let Some(info) = self.info(path) else { return };
        if info.details.clips.is_empty() && self.pending_clip.is_none() {
            return;
        }
        let index = self.pending_clip.unwrap_or(0);
        if index >= info.details.clips.len() {
            self.select_parent();
            return;
        }
        self.list.scroll_to_item(index);
        self.reset_edit(index);
        self.autoplay();
    }

    pub fn reset_edit(&mut self, clip: usize) {
        self.pending_clip = None;
        self.drag = None;
        self.edit = self.active.as_ref().and_then(|p| {
            let info = &self.info(p)?.details;
            Some(Edit::new(clip, info.clips.get(clip)?, info.fps))
        });
    }

    // Static models and clips with no duration still have a viewable mesh.
    fn preview_clip(&self) -> i32 {
        match &self.edit {
            Some(edit) if self.tab == Tab::Animation && edit.duration > 0. => edit.clip as i32,
            _ => -1,
        }
    }

    pub fn image(&self) -> Option<Arc<gpui::RenderImage>> {
        let (pose, image) = self.preview.as_ref()?;
        (pose.generation == self.entries.get(self.active.as_ref()?)?.generation
            && pose.clip == self.preview_clip())
        .then(|| image.clone())
    }
}

#[derive(Clone, Copy, Eq, PartialEq)]
struct Pose {
    generation: u64,
    clip: i32,
    view: View,
    frame: u32,
}

enum Kind {
    Inspect(Weak<()>),
    Pose(Pose),
    Save(usize),
    Preset(Settings),
    Settings,
    Extract,
}

struct Job {
    root: PathBuf,
    source: PathBuf,
    generation: u64,
    kind: Kind,
    data: Value,
}

enum Reply {
    Details(Info),
    Image(Arc<gpui::RenderImage>, Option<Sample>),
    Saved(PathBuf),
}

impl Job {
    fn execute(&self, worker: &mut Option<viewport::Worker>) -> io::Result<Result<Reply, String>> {
        if worker.is_none() {
            *worker = Some(viewport::Worker::open("--model-inspector")?);
        }
        let pipe = worker.as_mut().unwrap();
        let response = pipe.request(&self.data)?;
        if let Some(message) = response["error"].as_str() {
            return Ok(Err(message.to_owned()));
        }
        Ok(Ok(match self.kind {
            Kind::Inspect(_) => Reply::Details(serde_json::from_value(response)?),
            Kind::Save(_) | Kind::Settings | Kind::Extract | Kind::Preset(_) => {
                Reply::Saved(serde_json::from_value(response["path"].clone())?)
            }
            Kind::Pose(_) => {
                if let Some(code) = response["sample"]["recoveredFrom"].as_i64() {
                    diagnostics::report(format_args!(
                        "模型预览设备重置 (0x{:08X})，已切换至 WARP。", code as u32
                    ));
                }
                // GPUI's RenderImage and Studio's renderer both use BGRA.
                const BYTES: usize = 320 * 180 * 4;
                if response["bytes"] != BYTES {
                    return Err(io::Error::other("预览尺寸无效"));
                }
                let mut data = vec![0u8; BYTES];
                pipe.output.read_exact(&mut data)?;
                let frame = image::Frame::new(image::RgbaImage::from_raw(320, 180, data).unwrap());
                Reply::Image(
                    Arc::new(gpui::RenderImage::new([frame])),
                    serde_json::from_value(response["sample"].clone())?,
                )
            }
        }))
    }
}

fn start(cx: &mut Context<Studio>) -> mpsc::Sender<Job> {
    let (send, jobs) = mpsc::channel::<Job>();
    let (replies, ready) = async_channel::unbounded();
    std::thread::spawn(move || {
        let mut worker = None;
        loop {
            let job = match jobs.recv_timeout(Duration::from_secs(45)) {
                Ok(job) => job,
                Err(mpsc::RecvTimeoutError::Timeout) => {
                    worker = None;
                    continue;
                }
                Err(_) => break,
            };
            if matches!(&job.kind, Kind::Inspect(token) if token.strong_count() == 0) {
                continue;
            }
            let result = job.execute(&mut worker).unwrap_or_else(|error| {
                diagnostics::report(format_args!("模型工作进程通信失败，{error}"));
                worker = None;
                Err(format!("无法读取模型工作进程的响应，{error}"))
            });
            if replies.send_blocking((job, result)).is_err() {
                break;
            }
        }
    });
    cx.spawn(async move |studio, cx| {
        while let Ok((job, result)) = ready.recv().await {
            if studio
                .update(cx, |s, cx| {
                    s.model_result(job, result, cx);
                    cx.notify();
                })
                .is_err()
            {
                break;
            }
        }
    })
    .detach();
    send
}

impl Studio {
    pub(crate) fn model_part_count(&self, path: &Path) -> usize {
        self.session.models.info(path).map_or(0, Info::parts)
    }

    pub(crate) fn model_load_error(&self, path: &Path) -> Option<&str> {
        self.session
            .models
            .entries
            .get(path)?
            .result
            .as_ref()?
            .as_ref()
            .err()
            .map(String::as_str)
    }

    pub(crate) fn selected_model_part(&self) -> Option<usize> {
        let m = &self.session.models;
        if m.active.as_ref()? != &self.selected_file()?.path {
            return None;
        }
        m.part.or_else(|| {
            m.explicit_clip
                .then(|| m.edit.as_ref().map(|e| e.clip))
                .flatten()
        })
    }

    pub(crate) fn select_model_part(&mut self, index: usize) {
        let Some(path) = self.selected_file().map(|f| f.path.clone()) else {
            return;
        };
        let m = &mut self.session.models;
        let Some(part) = m.info(&path).and_then(|i| i.part(index)) else {
            return;
        };
        m.activate(Some(path));
        m.set_tab(match part.kind {
            "mesh" | "shape" => Tab::Model,
            "material" => Tab::Materials,
            "bone" => Tab::Rig,
            _ => return self.select_model_clip(index),
        });
        m.part = Some(index);
    }

    pub(crate) fn select_model_clip(&mut self, clip: usize) {
        let Some(path) = self.selected_file().map(|f| f.path.clone()) else {
            return;
        };
        let m = &mut self.session.models;
        m.activate(Some(path));
        m.select_clip(clip);
    }

    fn model_job(&mut self, path: &Path, kind: Kind, mut data: Value, cx: &mut Context<Self>) {
        let m = &mut self.session.models;
        let generation = m.entries[path].generation;
        let root = self.doc.project_root.clone();
        data["source"] = json!(path);
        data["root"] = json!(root);
        data["generation"] = json!(generation);
        let queue = m.queue.get_or_insert_with(|| start(cx));
        let job = Job {
            root,
            source: path.into(),
            generation,
            kind,
            data,
        };
        if let Err(error) = queue.send(job) {
            m.queue = None;
            self.model_result(error.0, Err("无法启动模型工作进程。".into()), cx);
        }
    }

    fn model_result(&mut self, job: Job, result: Result<Reply, String>, cx: &mut Context<Self>) {
        let m = &mut self.session.models;
        let current = m
            .entries
            .get_mut(&job.source)
            .filter(|item| item.generation == job.generation);
        match job.kind {
            Kind::Inspect(_) => {
                if let Some(item) = current {
                    item.result = Some(result.map(|reply| match reply {
                        Reply::Details(data) => data,
                        _ => unreachable!(),
                    }));
                }
            }
            Kind::Pose(pose) => {
                m.drawing = false;
                if current.is_some()
                    && m.active.as_ref() == Some(&job.source)
                    && matches!(m.tab, Tab::Model | Tab::Animation)
                    && pose.clip == m.preview_clip()
                {
                    match result {
                        Ok(Reply::Image(image, sample)) => {
                            // First-time model conversion can take longer than a whole clip.
                            if m.preview.is_none()
                                && pose.clip >= 0
                                && let Some(edit) = &mut m.edit
                                && edit.playback.is_some()
                            {
                                edit.playback = Some(Instant::now());
                            }
                            m.sample = sample;
                            if let Some((_, old)) = m.preview.replace((pose, image)) {
                                cx.drop_image(old, None);
                            }
                        }
                        Err(message) => {
                            if pose.clip < 0 {
                                m.still_error = Some(message);
                            } else if let Some(edit) = &mut m.edit {
                                edit.playback = None;
                                edit.preview_error = Some(message);
                            }
                        }
                        _ => unreachable!(),
                    }
                }
            }
            Kind::Preset(settings) => {
                m.saving = false;
                if job.root != self.doc.project_root {
                    return;
                }
                if let Err(message) = result {
                    self.error(message);
                    return;
                }
                for entry in m.entries.values_mut() {
                    if let Some(Ok(info)) = &mut entry.result {
                        info.preset = Some(settings);
                    }
                }
                self.log("已保存项目模型预设。选择其他模型后点击「项目」即可载入。".to_owned());
            }
            Kind::Settings | Kind::Extract => {
                m.saving = false;
                if job.root != self.doc.project_root {
                    return;
                }
                match result {
                    Err(message) => self.error(message),
                    Ok(Reply::Saved(path)) if matches!(job.kind, Kind::Settings) => {
                        m.changed(std::slice::from_ref(&path));
                        self.session.thumbnails.changed(std::slice::from_ref(&path));
                        self.viewport.post(json!({"op":"refreshLinks","root":job.root, "manual":true,"paths":[path]}));
                        self.log(format!(
                            "已保存模型导入设置，变换、碰撞和 LOD 用于新实例   {}",
                            path.display()
                        ));
                    }
                    Ok(Reply::Saved(path)) => {
                        self.log(format!("已提取至   {}", path.display()));
                        self.refresh_assets();
                        if self.selected_file().is_some_and(|f| f.path == job.source)
                            && path.starts_with(&self.session.assets.root)
                            && path.is_dir()
                        {
                            self.browse_folder(path);
                        }
                    }
                    _ => unreachable!(),
                }
            }
            Kind::Save(clip) => {
                m.saving = false;
                if job.root != self.doc.project_root {
                    return;
                }
                let saved = result.map(|reply| match reply {
                    Reply::Saved(path) => path,
                    _ => unreachable!(),
                });
                if current.is_some()
                    && m.active.as_ref() == Some(&job.source)
                    && let Some(edit) = m.edit.as_mut().filter(|e| e.clip == clip)
                {
                    edit.saved = Some(saved.clone());
                }
                match saved {
                    Ok(path) => {
                        self.viewport
                            .post(json!({"op":"indexModelClip","root":job.root,"path":path}));
                        self.log(format!("已保存动作片段   {}", path.display()));
                        if self.session.assets.filter.is_empty() {
                            self.refresh_assets();
                        }
                    }
                    Err(message) => self.error(message),
                }
            }
        }
    }

    pub(crate) fn sync_model_inspector(&mut self, w: &Window, cx: &mut Context<Self>) {
        let active = self
            .selected_file()
            .filter(|e| e.icon == "cube" && model_studio::renderable(&e.path))
            .map(|e| e.path.clone());
        let m = &mut self.session.models;
        m.activate(active.clone());
        if (m.edit.is_none() || m.tab != Tab::Animation)
            && matches!(
                self.session.text.as_ref().map(|t| t.field),
                Some(Field::Clip(_))
            )
        {
            self.session.text = None;
        }
        let expanded = &self.session.assets.tree.expanded_models;
        m.entries
            .retain(|path, _| Some(path) == active.as_ref() || expanded.contains_key(path));
        let missing: Vec<_> = active
            .iter()
            .chain(expanded.keys().filter(|p| Some(*p) != active.as_ref()))
            .filter(|p| !m.entries.contains_key(*p))
            .cloned()
            .collect();
        for path in missing {
            let m = &mut self.session.models;
            m.counter += 1;
            let alive = Arc::new(());
            let kind = Kind::Inspect(Arc::downgrade(&alive));
            m.entries.insert(
                path.clone(),
                Entry {
                    generation: m.counter,
                    _alive: alive,
                    result: None,
                },
            );
            self.model_job(&path, kind, json!({"op":"inspect"}), cx);
        }
        let hidden = self.wide
            || self.loading
            || self.session.world.mode.is_some()
            || self.session.pinned_inspector.is_some()
            || self.editing(Field::Component);
        let m = &mut self.session.models;
        if !hidden
            && m.tab == Tab::Animation
            && let Some(path) = &active
        {
            m.prepare_edit(path);
        }
        if m.preview.is_some()
            && m.image().is_none()
            && let Some((_, old)) = m.preview.take()
        {
            cx.drop_image(old, None);
        }
        if hidden || !matches!(m.tab, Tab::Model | Tab::Animation) {
            m.pause();
            return;
        }
        let Some(path) = active else { return };
        if m.drawing
            || m.info(&path)
                .is_none_or(|i| i.details.meshes.is_empty() || i.large() && !m.load_large)
        {
            return;
        }
        let clip = m.preview_clip();
        let (frame, normalized) = if clip >= 0 {
            let Some(edit) = &mut m.edit else { return };
            if edit.preview_error.is_some() {
                return;
            }
            if edit.playback.is_some() && m.preview.is_some() {
                edit.tick(Instant::now());
                w.request_animation_frame();
            }
            let frame = edit.frame();
            (frame, edit.seconds(frame) / edit.duration)
        } else {
            if m.still_error.is_some() {
                return;
            }
            (0, 0.)
        };
        let pose = Pose {
            generation: m.entries[&path].generation,
            clip,
            frame,
            view: m.view,
        };
        if !m
            .preview
            .as_ref()
            .is_some_and(|(previous, _)| *previous == pose)
        {
            m.drawing = true;
            self.model_job(
                &path,
                Kind::Pose(pose),
                json!({"op":"pose","clip":pose.clip,"normalized":normalized,"view":pose.view}),
                cx,
            );
        }
    }

    pub(crate) fn save_model_preset(&mut self, cx: &mut Context<Self>) {
        let m = &mut self.session.models;
        if m.saving || self.session.playing || self.doc.project_root.as_os_str().is_empty() {
            return;
        }
        let Some(path) = m.active.clone() else { return };
        let Some(info) = m.info(&path) else { return };
        let settings = m.draft.unwrap_or(info.settings);
        let request = json!({"op":"preset","stamp":info.stamp,"settings":settings});
        m.saving = true;
        self.model_job(&path, Kind::Preset(settings), request, cx);
    }

    pub(crate) fn import_model_options(&mut self, images: Option<bool>, cx: &mut Context<Self>) {
        let m = &mut self.session.models;
        if m.saving || self.session.playing || self.doc.project_root.as_os_str().is_empty() {
            return;
        }
        let Some(path) = m.active.clone() else { return };
        let Some(info) = m.info(&path) else { return };
        let (kind, request) = if let Some(images) = images {
            (
                Kind::Extract,
                json!({"op":"extract","stamp":info.stamp,"images":images}),
            )
        } else {
            let options = m.draft.unwrap_or(info.settings);
            (
                Kind::Settings,
                json!({"op":"settings","stamp":info.stamp,"settings":options,"previous":info.settings}),
            )
        };
        m.saving = true;
        self.model_job(&path, kind, request, cx);
    }

    pub(crate) fn export_clip(&mut self, cx: &mut Context<Self>) {
        self.finish_clip_input();
        let m = &self.session.models;
        if m.saving || self.session.playing {
            return;
        }
        let Some(path) = m.active.clone() else {
            return;
        };
        let (Some(edit), Some(info)) = (m.edit.as_ref(), m.info(&path)) else {
            return;
        };
        let Some((start, end)) = edit.range() else {
            return;
        };
        let clip = edit.clip;
        let data = json!({"op":"trim","clip":clip,"name":edit.name.trim(),"stamp":info.stamp,
            "start":edit.seconds(start),"end":edit.seconds(end),"glb":edit.glb});
        self.session.models.saving = true;
        self.session.models.pause();
        self.model_job(&path, Kind::Save(clip), data, cx);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn clip(duration: f32) -> Edit {
        Edit::new(
            2,
            &Clip {
                name: "Rig|Walk".into(),
                duration,
                channels: 3,
                fps: None,
            },
            30,
        )
    }

    #[test]
    fn rig_roles_allow_static_skeletons_and_unskinned_node_animation() {
        let path = Path::new("角色.glb");
        let mut model: Details = serde_json::from_value(json!({
            "meshes": ["身体"], "vertices": 100, "triangles": 30, "nodes": 1, "skins": 0,
            "bones": [], "materials": [], "textures": 0, "fps": 30, "clips": []
        }))
        .unwrap();
        assert_eq!(model.rig_label(), "未配置");
        assert!(model.motion_source.is_empty());
        assert!(model.rig_role(path).is_err());
        model.nodes = 3;
        assert_eq!(model.rig_role(path), Ok(RigRole::Target));
        model.nodes = 1;
        model.bones.push("Root".into());
        assert_eq!(model.rig_role(path), Ok(RigRole::Target));
        model.bones.clear();
        model.clips.push(Clip {
            name: "挥手".into(),
            duration: 1.,
            channels: 1,
            fps: None,
        });
        assert_eq!(model.rig_role(path), Ok(RigRole::Target));
        model.meshes.clear();
        assert_eq!(model.rig_role(path), Ok(RigRole::SourceOnly));
        assert!(model.rig_role(Path::new("角色.OBJ")).is_err());
        for kind in ["Humanoid", "Generic"] {
            model.rig = kind.into();
            assert!(model.rig_label().contains(kind));
        }
    }

    #[test]
    fn model_presets_keep_units_and_drop_unsupported_obj_options() {
        let original = Settings {
            scale: 0.01,
            axis: 1,
            ..Settings::default()
        };
        let actor = original.preset(3, 2, false);
        assert_eq!(
            (actor.collider, actor.lod, actor.axis, actor.scale),
            (3, 2, 1, 0.01)
        );
        assert!(actor.compact);
        let obj = Settings {
            normals: true,
            tangents: true,
            ..actor
        }
        .compatible(true);
        assert!(!obj.normals && !obj.tangents && !obj.compact);
        assert_eq!(obj.lod, 2);
    }

    #[test]
    fn subresource_rows_preserve_source_indices_across_kinds() {
        let info: Info = serde_json::from_value(json!({
            "details": {
                "meshes": ["A","A"], "vertices": 9, "triangles": 3, "nodes": 3, "skins": 1,
                "bones": ["Root","Hand"], "materials": ["Blue"], "textures": 1, "fps": 30,
                "shapes": [{"name":"Blink", "meshes":[0,1]}],
                "clips": [{"name":"Walk","duration":1.0,"channels":1}]
            }, "size": 10, "stamp": "10-0123"
        }))
        .unwrap();
        assert_eq!(info.parts(), 7);
        for (i, expected) in [
            ("clip", 0),
            ("mesh", 0),
            ("mesh", 1),
            ("material", 0),
            ("shape", 0),
            ("bone", 0),
            ("bone", 1),
        ]
        .into_iter()
        .enumerate()
        {
            let part = info.part(i).unwrap();
            assert_eq!((part.kind, part.index), expected);
            assert_eq!(part.can_drag(), expected.0 != "shape");
            assert_eq!(part.stamp, "10-0123");
        }
        assert_eq!(info.part(4).unwrap().name, "Blink");
        assert_eq!(info.details.shapes[0].meshes, [0, 1]);
        assert!(info.part(7).is_none());
        assert_eq!(info.settings.scale, 1.);
    }

    #[test]
    fn gltf_draft_survives_unrelated_assets_but_reload_tracks_real_inputs() {
        let file = PathBuf::from("Assets/Actor.gltf");
        for changed in [
            "Assets/BODY.bin",
            "Assets/skin/paint.ktx2",
            "Assets/skin",
            "Assets/Actor.gltf",
        ] {
            let info = serde_json::from_value(json!({
                "details": {
                    "meshes": [], "vertices": 0, "triangles": 0, "nodes": 0, "skins": 0,
                    "bones": [], "materials": [], "textures": 0, "fps": 30, "clips": []
                },
                "size": 1, "stamp": "test",
                "dependencies": ["Assets/body.bin", "Assets/skin/paint.ktx2"]
            }))
            .unwrap();
            let mut state = State::default();
            state.activate(Some(file.clone()));
            state.entries.insert(
                file.clone(),
                Entry {
                    generation: 1,
                    _alive: Arc::new(()),
                    result: Some(Ok(info)),
                },
            );
            state.edit = Some(clip(1.));
            state.set_input(Input::Start, "7".into());
            state.changed(&["Assets/unrelated.png".into(), "Assets/other.bin".into()]);
            assert_eq!(state.edit.as_ref().unwrap().start, "7");
            state.changed(&[changed.into()]);
            assert!(state.edit.is_none() && !state.entries.contains_key(&file));
        }
    }

    #[test]
    fn switching_clips_recalculates_the_trim_grid_and_seconds() {
        let file = PathBuf::from("actions.glb");
        let info = serde_json::from_value(json!({
            "details": {
                "meshes": [], "vertices": 0, "triangles": 0, "nodes": 0, "skins": 0,
                "bones": [], "materials": [], "textures": 0, "fps": 30,
                "clips": [
                    {"name": "A", "duration": 1.5, "channels": 1, "fps": 24},
                    {"name": "B", "duration": 1.5, "channels": 1, "fps": 60},
                    {"name": "C", "duration": 1.5, "channels": 1}
                ]
            },
            "size": 1, "stamp": "test"
        }))
        .unwrap();
        let mut state = State::default();
        state.entries.insert(
            file.clone(),
            Entry {
                generation: 1,
                _alive: Arc::new(()),
                result: Some(Ok(info)),
            },
        );
        state.activate(Some(file.clone()));
        for (index, fps, last) in [(0, 24, 36), (1, 60, 90), (2, 30, 45), (0, 24, 36)] {
            state.reset_edit(index);
            let edit = state.edit.as_ref().unwrap();
            assert_eq!(edit.range(), Some((0, last)));
            assert_eq!(edit.fps, fps);
            assert_eq!(edit.seconds(fps / 2), 0.5);
            assert_eq!(edit.seconds(last), 1.5);
        }
        state.activate(None);
        state.show_animation(file.clone(), 2);
        state.prepare_edit(&file);
        assert_eq!(state.edit.as_ref().unwrap().clip, 2);
        state.activate(None);
        state.show_animation(file.clone(), 3);
        state.prepare_edit(&file);
        assert!(state.edit.is_none());
        assert_eq!(state.tab, Tab::Model);
    }

    fn preview_state(large: bool, mesh: bool) -> (State, PathBuf) {
        let file = PathBuf::from("Assets/Actor.glb");
        let info = serde_json::from_value(json!({
            "details": {
                "meshes": if mesh { vec!["Body"] } else { vec![] },
                "vertices": 100, "triangles": 50, "nodes": 3, "skins": 1,
                "bones": ["Root"], "materials": [], "textures": 0, "fps": 30,
                "clips": [
                    {"name": "Walk", "duration": 1., "channels": 1},
                    {"name": "Run", "duration": 0.5, "channels": 1},
                    {"name": "Still", "duration": 0., "channels": 0}
                ]
            },
            "size": if large { 16 << 20 } else { 1234 }, "stamp": "test"
        }))
        .unwrap();
        let mut state = State::default();
        state.activate(Some(file.clone()));
        state.entries.insert(
            file.clone(),
            Entry {
                generation: 1,
                _alive: Arc::new(()),
                result: Some(Ok(info)),
            },
        );
        (state, file)
    }

    #[test]
    fn animation_tab_autoplays_selection_and_respects_pause_on_redraw() {
        let (mut state, file) = preview_state(false, true);
        state.set_tab(Tab::Animation);
        state.prepare_edit(&file);
        assert_eq!(state.preview_clip(), 0);
        assert!(state.edit.as_ref().unwrap().playback.is_some());
        state.edit.as_mut().unwrap().toggle();
        state.prepare_edit(&file);
        assert!(state.edit.as_ref().unwrap().playback.is_none());

        state.select_clip(1);
        assert_eq!(state.preview_clip(), 1);
        let edit = state.edit.as_ref().unwrap();
        assert!(edit.playback.is_some());
        assert_eq!((edit.frame(), edit.last), (0, 15));
        state.set_tab(Tab::Model);
        assert!(state.edit.as_ref().unwrap().playback.is_none());
        assert_eq!(state.preview_clip(), -1);
        state.set_tab(Tab::Animation);
        assert_eq!(state.preview_clip(), 1);
        assert!(state.edit.as_ref().unwrap().playback.is_some());
        state.select_clip(2);
        assert!(state.edit.as_ref().unwrap().playback.is_none());
        assert_eq!(state.preview_clip(), -1);
    }

    #[test]
    fn large_model_loads_on_animation_request_and_source_only_stays_idle() {
        let (mut state, file) = preview_state(true, true);
        assert!(!state.load_large);
        state.set_tab(Tab::Animation);
        state.prepare_edit(&file);
        assert!(state.load_large && state.edit.as_ref().unwrap().playback.is_some());
        let (mut state, _) = preview_state(true, true);
        state.select_clip(0);
        assert!(state.load_large && state.edit.as_ref().unwrap().playback.is_some());
        let (mut state, _) = preview_state(false, false);
        state.select_clip(1);
        assert!(state.edit.as_ref().unwrap().playback.is_none());
    }

    #[test]
    fn scrubbing_progress_pauses_without_moving_trim_handles_and_replays_the_range() {
        let (mut state, _) = preview_state(false, true);
        state.select_clip(0);
        let bounds = Bounds::new(gpui::point(px(10.), px(0.)), size(px(300.), px(5.)));
        state.start_drag(bounds, px(10.), Track::Trim);
        state.move_handle(px(70.), false);
        state.start_drag(bounds, px(310.), Track::Trim);
        state.move_handle(px(250.), false);
        state.edit.as_mut().unwrap().toggle();

        state.start_drag(bounds, px(70.), Track::Progress);
        state.move_handle(px(350.), false);
        let edit = state.edit.as_mut().unwrap();
        assert_eq!(edit.frame(), 30);
        assert_eq!(edit.range(), Some((6, 24)));
        assert!(edit.playback.is_none());
        state.start_drag(bounds, px(250.), Track::Progress);
        state.move_handle(px(160.), false);
        let edit = state.edit.as_mut().unwrap();
        assert_eq!(edit.range(), Some((6, 24)));
        edit.toggle();
        assert_eq!(edit.frame(), 15);
        edit.play(true);
        assert_eq!(edit.frame(), 6);
        assert!(edit.playback.is_some());
    }

    #[test]
    fn trim_keeps_the_exact_final_sample_between_grid_lines() {
        let mut e = clip(0.98);
        assert_eq!(e.name, "Rig_Walk_片段");
        assert_eq!(e.range(), Some((0, 30)));
        assert_eq!(e.seconds(30), 0.98);
        e.drag(Handle::Cursor, 1.);
        assert_eq!(e.frame(), 30);
        e.drag(Handle::Start, 0.2);
        e.drag(Handle::End, 0.8);
        assert_eq!(e.range(), Some((6, 24)));
        assert!((e.seconds(24) - e.seconds(6) - 0.6).abs() < 1e-6);
        assert_eq!(clip(0.001).range(), Some((0, 1)));
        assert_eq!(clip(0.).range(), None);
        assert_eq!(clip(0.1 + 0.2).last, 9);
        assert_eq!(clip(3841. / 30.).last, 3841);
    }

    #[test]
    fn range_handles_cannot_cross_or_produce_an_empty_clip() {
        let mut e = clip(1.);
        e.drag(Handle::End, -0.1);
        e.drag(Handle::Start, 1.5);
        assert_eq!(e.range(), Some((0, 1)));
        e.drag(Handle::End, 1.2);
        e.drag(Handle::Start, 2.);
        assert_eq!(e.range(), Some((29, 30)));
        for invalid in ["-1", "31", "29", "NaN", "0.3", ""] {
            e.end = invalid.into();
            assert_eq!(e.range(), None);
        }
    }

    #[test]
    fn playback_loops_within_the_trim_and_stops_on_text_edits() {
        let mut state = State {
            edit: Some(clip(1.)),
            ..Default::default()
        };
        state.set_input(Input::Start, "6".into());
        state.set_input(Input::End, "24".into());
        let e = state.edit.as_mut().unwrap();
        e.toggle();
        let start = e.playback.unwrap();
        e.tick(start + Duration::from_millis(700));
        assert!((e.cursor - 0.3).abs() < 1e-5);
        state.set_input(Input::Start, "12".into());
        let e = state.edit.as_ref().unwrap();
        assert_eq!(e.frame(), 12);
        assert!(e.playback.is_none());
    }
}
