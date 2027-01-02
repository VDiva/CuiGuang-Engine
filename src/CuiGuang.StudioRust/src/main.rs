#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod asset_menu;
mod checks;
mod classic;
mod commands;
mod debug_tools;
mod diagnostics;
mod document;
mod flight;
mod handles;
mod hub;
mod input;
mod layout;
mod level;
mod links;
mod model_inspector;
mod model_studio;
mod motion;
mod native_menu;
mod object_menu;
mod play_input;
mod performance;
mod preferences;
mod profile_capture;
mod project;
mod recovery;
mod slider;
mod source;
mod team;
mod thumbnails;
mod tiles;
mod ui;
mod viewport;
mod views;
mod view_tools;
mod workbenches;
mod world;

use checks::Check;
use commands::{Action, Gesture, Menu, Tool};
use document::{Document, Transform};
use gpui::{
    App, Bounds, Context, FocusHandle, KeyDownEvent, MouseButton, MouseMoveEvent, Pixels, Point,
    ScrollStrategy, TitlebarOptions, UniformListScrollHandle, Window, WindowBounds, WindowOptions,
    prelude::*, px, size,
};
use gpui_platform::application;
use input::{Field, TextEdit};
use preferences::Preferences;
use serde_json::{Value, json};
use std::{path::PathBuf, time::Duration};
use viewport::Viewport;
use windows_sys::Win32::UI::WindowsAndMessaging::*;

struct Scrub {
    axis: usize,
    before: Transform,
    start: f32,
    changed: bool,
}

#[derive(serde::Deserialize, serde::Serialize)]
struct Profile {
    configuration: Option<String>,
    memory: Option<performance::Memory>,
    #[serde(default)]
    timeline: Vec<FrameSample>,
    #[serde(skip)]
    selected: Option<usize>,
    samples: Vec<f64>,
    mean: f64,
    p95: f64,
    simulation: f64,
    render: f64,
    ecs: Option<BehaviourEcsStats>,
    batch: Option<BehaviourBatchStats>,
    gpu: Option<GpuTiming>,
    resources: Option<RenderResources>,
    lights: Option<u32>,
    shadowed: Option<u32>,
    #[serde(rename="tileMean")]
    tile_mean: Option<f32>,
    omitted: Option<u32>,
}

#[derive(serde::Deserialize, serde::Serialize)]
struct FrameSample {
    #[serde(default)]
    extra: performance::Extra,
    id: i32, simulation: f64, submit: f64, present: f64, step: StepTimes, gpu: Option<GpuTiming>,
    #[serde(rename = "stepBytes")]
    step_bytes: Option<u64>,
    #[serde(rename = "renderStats")]
    render_stats: Option<RenderEcsStats>,
}
#[derive(serde::Deserialize, serde::Serialize)]
struct StepTimes {
    loading: f64, #[serde(rename="fixedPhysics")] physics: f64, scripts: f64, animation: f64, components: f64,
    #[serde(flatten)]
    detail: performance::StepDetail,
}

impl Profile {
    fn save_frames(&self) -> std::io::Result<std::path::PathBuf> {
        self.write_frames(false)
    }
    fn write_frames(&self, extended: bool) -> std::io::Result<std::path::PathBuf> {
        use std::io::Write;
        let path=std::env::temp_dir().join(format!("CuiGuang-frames-{}.csv",std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH).unwrap_or_default().as_nanos()));
        let mut file=std::io::BufWriter::new(std::fs::File::create_new(&path)?);
        let header=if extended {performance::EXTRA_COLUMNS} else {""};
        writeln!(file,"frame,interval_ms,simulation_ms,loading_ms,fixed_physics_ms,scripts_ms,animation_ms,components_ms,submission_ms,present_ms,gpu_ms,shadow_ms,opaque_ms,transparent_ms,post_ms,overlay_ms{header}")?;
        for (f,t) in self.timeline.iter().zip(&self.samples) {
            let gpu=f.gpu.as_ref().map(|g|format!("{},{},{},{},{},{}",g.total,g.shadows,g.opaque,g.transparent,g.post,g.overlay)).unwrap_or_else(||",,,,,".into());
            let extra=if extended {f.csv_details()} else {String::new()};
            writeln!(file,"{},{},{},{},{},{},{},{},{},{},{}{extra}",f.id,t,f.simulation,f.step.loading,f.step.physics,f.step.scripts,f.step.animation,f.step.components,f.submit,f.present,gpu)?;
        }
        file.flush()?;
        Ok(path)
    }
    fn merge(&mut self, incoming: Self) {
        if self.selected.is_none(){*self=incoming;return}
        for new in incoming.timeline {
            if new.gpu.is_some() && let Some(old)=self.timeline.iter_mut().find(|f| f.id==new.id && f.gpu.is_none()) {
                old.gpu=new.gpu;
            }
        }
    }
}

#[derive(serde::Deserialize, serde::Serialize)]
#[serde(rename_all = "PascalCase")]
struct BehaviourEcsStats {
    entities: u32,
    fixed_update: u32,
    update: u32,
    late_update: u32,
    motion_components: u32,
}

#[derive(serde::Deserialize, serde::Serialize)]
#[serde(rename_all = "PascalCase")]
struct BehaviourBatchStats {
    kernels: u32,
    evaluated: u32,
    parallel_rows: u32,
    replayed: u32,
    main_thread_calls: u32,
}

#[derive(serde::Deserialize, serde::Serialize)]
#[serde(rename_all = "PascalCase")]
struct RenderEcsStats {
    #[serde(flatten)]
    detail: performance::DrawDetail,
    entities: u32,
    transform_updates: u32,
    normal_updates: u32,
    instanced_objects: u32,
    draw_calls: u32,
}

#[derive(serde::Deserialize, serde::Serialize)]
#[serde(rename_all = "PascalCase")]
struct GpuTiming {
    captures: Option<f64>,
    total: f64,
    shadows: f64,
    opaque: f64,
    scene_setup_and_reflections: Option<f64>,
    geometry: Option<f64>,
    deferred_lighting: Option<f64>,
    sky_and_opaque_passes: Option<f64>,
    transparent: f64,
    post: f64,
    overlay: f64,
}

#[derive(serde::Deserialize, serde::Serialize)]
#[serde(rename_all = "PascalCase")]
struct RenderResources {
    geometry_bytes: Option<u64>,
    texture_bytes: Option<u64>,
    target_bytes: Option<u64>,
    meshes: u32,
    textures: u32,
    estimated_bytes: u64,
    local_usage: Option<u64>,
    local_budget: Option<u64>,
}

struct Source {
    path: PathBuf,
    line: usize,
    lines: Vec<String>,
    scroll: UniformListScrollHandle,
}

struct LogEntry {
    failed: bool,
    diagnostic: bool,
    text: String,
    location: Option<(PathBuf, usize)>,
}

struct ReqTracker {
    next: u64,
    busy: Option<u64>,
    loading: Option<u64>,
    saving: Option<u64>,
}

impl ReqTracker {
    fn new(initial_load: Option<u64>) -> Self {
        Self {
            next: initial_load.map_or(1, |id| id + 1),
            busy: None,
            loading: initial_load,
            saving: None,
        }
    }

    fn allocate(&mut self) -> u64 {
        let id = self.next;
        self.next = self.next.wrapping_add(1).max(1);
        id
    }

    fn start_busy(&mut self) -> u64 {
        let id = self.allocate();
        self.busy = Some(id);
        id
    }

    fn start_loading(&mut self) -> u64 {
        let id = self.allocate();
        self.loading = Some(id);
        id
    }

    fn start_saving(&mut self) -> u64 {
        let id = self.allocate();
        self.saving = Some(id);
        id
    }

    fn finish_busy(&mut self, req_id: Option<u64>) -> bool {
        if self.busy.is_some() && req_id == self.busy {
            self.busy = None;
            true
        } else {
            false
        }
    }

    fn finish_loading(&mut self, req_id: Option<u64>) -> bool {
        if self.loading.is_some() && req_id == self.loading {
            self.loading = None;
            true
        } else {
            false
        }
    }

    fn finish_saving(&mut self, req_id: Option<u64>) -> bool {
        if self.saving.is_some() && req_id == self.saving {
            self.saving = None;
            true
        } else {
            false
        }
    }

    fn clear_all(&mut self) {
        self.busy = None;
        self.loading = None;
        self.saving = None;
    }
}

struct Studio {
    viewport: Viewport,
    window_handle: gpui::AnyWindowHandle,
    focus: FocusHandle,
    tree: UniformListScrollHandle,
    inspector: gpui::ScrollHandle,
    doc: Document,
    status: String,
    stats: String,
    fps: u64,
    displayed_fps: u64,
    failed: bool,
    loading: bool,
    has_frame: bool,
    disconnected: bool,
    auto_restarts: u8,
    last_scene_path: String,
    recovery_prompt: Option<recovery::RecoveryOffer>,
    opening: String,
    saving: bool,
    reqs: ReqTracker,
    classic: Option<classic::Editor>,
    workbenches: workbenches::Workbenches,
    open_after_save: bool,
    close_after_save: bool,
    preferences: Preferences,
    backup_timer: Option<gpui::Task<()>>,
    session: Session,
    grid: bool,
    display: view_tools::Display,
    live: bool,
    wide: bool,
    drag: Option<(MouseButton, Point<Pixels>)>,
    scrub: Option<Scrub>,
    entry: Option<(usize, String)>,
    check: Option<Check>,
    benchmark: Option<motion::Motion>,
}

#[derive(Default)]
struct Session {
    views: views::State,
    placement_palette: bool,
    restart: bool,
    orbit: bool,
    context_click: Option<Point<Pixels>>,
    playing: bool,
    paused: bool,
    blueprint_banner: Option<String>,
    ortho: bool,
    before_2d: Option<(bool, bool)>,
    flight: flight::Flight,
    game: bool,
    game_released: bool,
    busy: bool,
    tool: Tool,
    axis: Option<usize>,
    handles: Vec<handles::Segment>,
    ui_rect: Option<handles::UiRect>,
    snap: bool,
    snap_steps: Option<[f32; 3]>,
    placing_asset: bool,
    place_kind: Option<&'static str>,
    world: world::World,
    director: ui::director::Director,
    tiles: tiles::Brush,
    hidden: std::collections::HashSet<usize>,
    isolated: bool,
    center_pivot: bool,
    local_axes: bool,
    gesture: Option<Gesture>,
    slider: Option<slider::Drag>,
    color_dialog: bool,
    drawer_closed: bool,
    layout: layout::Layout,
    docking: Option<layout::Drag>,
    console: bool,
    logs: Vec<LogEntry>,
    log_view: debug_tools::Console,
    skipped_edits: std::collections::HashSet<u64>,
    source: Option<Source>,
    profiling: bool,
    profile: Option<Profile>,
    perf: performance::Controls,
    review: Option<profile_capture::Review>,
    assets: project::Browser,
    thumbnails: thumbnails::Cache,
    models: model_inspector::State,
    links: links::Pending,
    component_button: std::rc::Rc<std::cell::Cell<Bounds<Pixels>>>,
    picker: ui::picker::Picker,
    folded: std::collections::HashSet<usize>,
    detail_filter: String,
    filtered_folds: std::collections::HashSet<usize>,
    reveal_environment: bool,
    anchor_picker: bool,
    text: Option<TextEdit>,
    bottom: f32,
    outliner: f32,
    right: f32,
    resize: Option<(u8, f32, f32)>,
    held: std::collections::HashSet<String>,
    cursor: play_input::PlayCursor,
    composing: bool,
    selected_asset: Option<usize>,
    copied: bool,
    component_copied: bool,
    pinned_inspector: Option<u64>,
    favorite_fields: std::collections::BTreeSet<String>,
    only_favorites: bool,
    hierarchy_collapsed: bool,
    hierarchy_drag: Option<(usize, Point<Pixels>)>,
}

impl Session {
    const DEFAULT_LAYOUT: (f32, f32, f32) = (294., 370., 274.);

    fn fit_panels(&mut self, width: f32, height: f32) {
        // Keep space for the viewport toolbar and for the scrollable details panel.
        let side = (width - 580.).max(300.);
        if self.layout.split() {
            self.layout.tree_width = self.layout.tree_width.clamp(190., (side - 304.).max(190.));
            self.right = self.right.clamp(300., (side - self.layout.tree_width - 4.).max(300.));
        } else {
            self.right = self.right.clamp(300., side);
        }
        self.bottom = self.bottom.clamp(186., (height - 390.).max(186.));
        let drawer = if self.layout.full_drawer && !self.drawer_closed { self.bottom + 4. } else { 0. };
        self.outliner = self.outliner.clamp(150., (height - drawer - 350.).max(150.));
    }
}

fn confirm_discard(window: &Window) -> bool {
    // SAFETY: both strings are static UTF-16 and the window owns the modal.
    unsafe {
        MessageBoxW(
            viewport::native_id(window),
            windows_sys::w!("场景有尚未保存的修改。确认放弃这些修改？"),
            windows_sys::w!("淬光 Studio"),
            MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2,
        ) == IDYES
    }
}

impl Studio {
    fn attach_bridge_events(
        events: async_channel::Receiver<Value>,
        editor: gpui::AnyWindowHandle,
        cx: &mut Context<Self>,
    ) {
        cx.spawn(async move |this, cx| {
            while let Ok(message) = events.recv().await {
                if message["kind"] == "contextPicked" {
                    let req_id = message["reqId"].as_u64();
                    let hit = message["id"].as_u64().map(|id| id as usize);
                    let _ = editor.update(cx, |_, w, cx| {
                        let _ = this.update(cx, |s, cx| {
                            s.finish_busy(req_id);
                            if w.is_window_active() {
                                s.object_context(hit, w, cx);
                            }
                        });
                    });
                    continue;
                }
                if this
                    .update(cx, |s, cx| {
                        let size =
                            (s.benchmark.is_some() && message["kind"] == "stats").then(|| {
                                (
                                    message["width"].as_u64().unwrap(),
                                    message["height"].as_u64().unwrap(),
                                )
                            });
                        let kind = message["kind"].as_str().unwrap_or_default().to_string();
                        // A mouse-only turn still returns a pose for picking on release.
                        // D3D presents it directly. Let pointer_up refresh the panels.
                        let defer_repaint = kind == "stats"
                            && s.has_frame
                            && s.looking()
                            && message["fpsSample"] == false;
                        if kind == "built"
                            && let Some(path) = message["path"].as_str()
                        {
                            cx.reveal_path(std::path::Path::new(path));
                        }
                        s.receive(message, cx);
                        if matches!(kind.as_str(), "loaded" | "saved") {
                            let name = s
                                .doc
                                .project_file
                                .file_stem()
                                .and_then(|p| p.to_str())
                                .unwrap_or(&s.doc.name);
                            let title = format!("{name}    /    淬光 Studio 场景编辑器");
                            let _ = editor.update(cx, |_, w, _| w.set_window_title(&title));
                        }
                        if kind == "saved"
                            && std::mem::take(&mut s.close_after_save)
                            && !s.doc.dirty()
                        {
                            // A second project (or the Hub) may still be open.
                            let _ = editor.update(cx, |_, window, _| window.remove_window());
                            return;
                        }
                        if let Some(test) = s.benchmark.take() {
                            test.update(s, size, cx);
                        }
                        if s.check.is_some() {
                            s.verify(&kind, cx);
                        }
                        if !defer_repaint {
                            cx.notify();
                        }
                    })
                    .is_err()
                {
                    break;
                }
            }
        })
        .detach();
    }

    fn new(
        window: &mut Window,
        cx: &mut Context<Self>,
        path: String,
        check: Option<Check>,
        benchmark: Option<motion::Motion>,
        initial_scene: Option<PathBuf>,
    ) -> Self {
        let focus = cx.focus_handle();
        focus.focus(window, cx);
        let (viewport, events) = Viewport::open(window)
            .expect("无法启动渲染进程，请检查渲染桥文件。源码版可运行 启动.cmd --rust 重新构建。");
        let owner = cx.weak_entity();
        let editor = window.window_handle();
        window.on_window_should_close(cx, move |window, cx| {
            owner
                .update(cx, |s, cx| s.try_close(window, cx))
                .unwrap_or(true)
        });
        Self::attach_bridge_events(events, editor, cx);
        if check.is_some() || benchmark.is_some() {
            let timeout = if benchmark.is_some() { 90 } else { 30 };
            cx.spawn(async move |_, cx| {
                cx.background_executor()
                    .timer(Duration::from_secs(timeout))
                    .await;
                std::process::exit(3);
            })
            .detach();
        }
        cx.observe_window_activation(window, |s, w, cx| {
            if !w.is_window_active() {
                s.release_keys();
                if s.session.placing_asset {
                    cx.stop_active_drag(w);
                    s.cancel_placement();
                }
                s.session.docking = None;
                s.session.resize = None;
                s.session.slider = None;
                s.session.models.pause();
                s.dismiss_component_picker(w, cx);
            } else if s.accepts_game_input() {
                s.session.cursor.capture(&s.viewport);
            }
        })
        .detach();
        let initial_req = 1;
        viewport.post(json!({"op":"load", "path": path, "initialScene":initial_scene, "reqId": initial_req}));
        let (outliner, right, bottom) = Session::DEFAULT_LAYOUT;
        let mut session = Session { outliner, right, bottom, ..Default::default() };
        if check.is_none() && benchmark.is_none() {
            session.layout = layout::Layout::level();
            session.restore_layout();
            session.load_field_favorites();
        }
        Self {
            opening: Self::scene_label(std::path::Path::new(&path)),
            last_scene_path: path,
            has_frame: false,
            disconnected: false,
            auto_restarts: 0,
            recovery_prompt: None,
            viewport,
            window_handle: editor,
            focus,
            check,
            tree: UniformListScrollHandle::new(),
            inspector: gpui::ScrollHandle::new(),
            doc: Document::default(),
            status: "正在准备渲染器…".to_string(),
            stats: String::new(),
            fps: 0,
            displayed_fps: 0,
            failed: false,
            loading: true,
            saving: false,
            reqs: ReqTracker::new(Some(initial_req)),
            classic: classic::Editor::detect(),
            workbenches: Default::default(),
            open_after_save: false,
            close_after_save: false,
            preferences: Preferences::default(),
            backup_timer: None,
            session,
            grid: false,
            display: view_tools::Display::default(),
            live: false,
            wide: benchmark.is_some(),
            benchmark,
            drag: None,
            scrub: None,
            entry: None,
        }
    }

    pub fn restart_bridge(&mut self, cx: &mut Context<Self>) {
        self.dismiss_media();
        self.release_keys();
        self.cancel_inspector_input();
        match self.viewport.restart() {
            Ok(events) => {
                self.disconnected = false;
                self.failed = false;
                self.has_frame = false;
                self.display = view_tools::Display::default();
                self.live = false;
                self.displayed_fps = 0;
                self.fps = 0;
                self.session.profiling = false;
                self.session.profile = None;
                self.session.review = None;
                self.session.skipped_edits.clear();
                self.session.playing = false;
                self.session.paused = false;
                self.session.game = false;
                self.session.busy = false;
                self.session.copied = false;
                self.session.component_copied = false;
                self.session.pinned_inspector = None;
                self.saving = false;
                self.open_after_save = false;
                self.close_after_save = false;
                self.reqs.clear_all();
                Self::attach_bridge_events(events, self.window_handle, cx);
                let reload_path = if self.doc.project_explicit
                    && !self.doc.project_file.as_os_str().is_empty()
                {
                    self.doc.project_file.to_string_lossy().into_owned()
                } else if !self.doc.path.as_os_str().is_empty() {
                    self.doc.path.to_string_lossy().into_owned()
                } else {
                    self.last_scene_path.clone()
                };
                self.opening = Self::scene_label(std::path::Path::new(&reload_path));
                self.status = "正在重启渲染进程并重新加载场景…".into();
                let scene = (self.doc.project_explicit && self.doc.path.starts_with(self.doc.project_root.join("Assets")))
                    .then_some(&self.doc.path);
                self.load_request(json!({"op":"load","path":reload_path,"initialScene":scene}));
            }
            Err(err) => {
                self.disconnected = true;
                self.error(format!("无法重启渲染进程：{err}"));
            }
        }
    }

    pub fn finish_busy(&mut self, req_id: Option<u64>) -> bool {
        if self.reqs.finish_busy(req_id) {
            self.session.busy = false;
            true
        } else {
            false
        }
    }

    fn finish_loading(&mut self, req_id: Option<u64>) -> bool {
        if self.reqs.finish_loading(req_id) {
            self.loading = false;
            true
        } else {
            false
        }
    }

    fn finish_saving(&mut self, req_id: Option<u64>) -> bool {
        if self.reqs.finish_saving(req_id) {
            self.saving = false;
            true
        } else {
            false
        }
    }

    fn log(&mut self, text: impl Into<String>) {
        self.status = text.into();
        self.failed = false;
        if self.session.logs.len() >= 300 {
            // Keep the last compilation's diagnostics until the next diagnostic run.
            if let Some(old) = self.session.logs.iter().position(|entry| !entry.diagnostic) {
                self.session.logs.remove(old);
            }
        }
        self.session.logs.push(LogEntry {
            failed: false,
            diagnostic: false,
            text: self.status.clone(),
            location: None,
        });
    }

    fn scene_label(path: &std::path::Path) -> String {
        path.file_stem()
            .and_then(|s| s.to_str())
            .unwrap_or("云霞渡")
            .to_owned()
    }

    fn error(&mut self, text: impl Into<String>) {
        self.log(text);
        self.failed = true;
        self.session.logs.last_mut().unwrap().failed = true;
    }

    fn history(&mut self, data: &Value) {
        if let Some(value) = data["canUndo"].as_bool() {
            self.doc.undo = value;
        }
        if let Some(value) = data["canRedo"].as_bool() {
            self.doc.redo = value;
        }
        if let Some(value) = data["dirty"].as_bool() {
            self.doc.dirty = value;
        }
    }

    fn receive(&mut self, mut message: Value, cx: &mut Context<Self>) {
        let req_id = message["reqId"].as_u64();
        match message["kind"].as_str() {
            Some("viewState") => {
                if let Ok(status) = serde_json::from_value(message) {
                    self.session.views.info = status;
                }
            }
            Some("auxReady") => self.session.views.ready = message["panes"].as_u64().unwrap_or_default(),
            Some("auxError") => {
                self.session.views.failed = true;
                self.session.views.quad = false;
                self.error(message["message"].as_str().unwrap_or("辅助视口不可用"));
            }
            Some("projectionChanged") => {
                if let Some(ortho) = message["ortho"].as_bool() {
                    self.session.ortho = ortho;
                }
            }
            Some("loaded") => {
                self.session.director = Default::default();
                self.session.perf=Default::default();
                self.session.views = views::State::default();
                self.release_keys();
                self.session.world = world::World::default();
                self.session.tiles = tiles::Brush::default();
                self.disconnected = false;
                self.finish_loading(req_id);
                self.finish_busy(req_id);
                self.apply_preferences(message["preferences"].take(), cx);
                let is_2d = message["template"] == "2d";
                match serde_json::from_value::<Document>(message) {
                    Ok(doc) if !doc.nodes.is_empty() && doc.id < doc.nodes.len() => {
                        // The document arrives before Draw/Present. Retain the
                        // loading view until a matching stats acknowledgement.
                        self.has_frame = false;
                        self.stats.clear();
                        self.fps = 0;
                        self.displayed_fps = 0;
                        self.session.handles.clear();
                        self.session.ui_rect = None;
                        self.session.profile = None;
                        if self.session.review.take().is_some() && self.session.profiling {
                            self.viewport.post(json!({"op":"profile","value":true}));
                        }
                        if self.doc.project_root != doc.project_root {
                            self.session.logs.retain(|entry| !entry.diagnostic);
                            self.session.log_view = Default::default();
                            self.session.copied = false;
                            self.session.component_copied = false;
                        }
                        self.doc = doc;
                        self.prepare_workbenches(cx);
                        if self.doc.project_explicit
                            && !self.doc.project_file.as_os_str().is_empty()
                        {
                            self.last_scene_path =
                                self.doc.project_file.to_string_lossy().into_owned();
                        } else if !self.doc.path.as_os_str().is_empty() {
                            self.last_scene_path = self.doc.path.to_string_lossy().into_owned();
                        }
                        self.session.folded.clear();
                        self.inspector = gpui::ScrollHandle::new();
                        self.tree = UniformListScrollHandle::new();
                        self.reveal();
                        self.entry = None;
                        self.scrub = None;
                        self.session.gesture = None;
                        self.session.text = None;
                        self.session.pinned_inspector = None;
                        self.session.selected_asset = None;
                        self.session.source = None;
                        self.session.game = false;
                        self.session.hidden.clear();
                        self.session.isolated = false;
                        self.session.place_kind = None;
                        self.session.placing_asset = false;
                        self.sync_pivot();
                        self.session.ortho = self.doc.ortho;
                        self.session.anchor_picker = false;
                        // A 2D template turns on the XY grid on entry. Keep the user's
                        // toggle between scenes, and restore the 3D grid on exit.
                        let old_grid = self.session.before_2d.map(|(_, grid)| grid);
                        self.session.before_2d = (is_2d && self.doc.ortho)
                            .then_some((false, old_grid.unwrap_or(self.grid)));
                        if self.session.before_2d.is_some() {
                            self.viewport
                                .post(json!({"op":"planeView","value":true,"initial":true}));
                        }
                        match (is_2d, old_grid) {
                            (true, None) => self.set_grid(true),
                            (false, Some(grid)) => self.set_grid(grid),
                            _ => {}
                        }
                        if self.doc.project_explicit
                            && self.check.is_none()
                            && self.benchmark.is_none()
                        {
                            if let Err(error) = hub::remember(&self.doc.project_file) {
                                self.log(format!("最近项目未更新   {error}"));
                            }
                        }
                        self.session.assets.load(&self.doc);
                        self.session.models.changed(&[]);
                        self.session.thumbnails.changed(&[]);
                        self.session.links.reset();
                        self.check_recovery_backup();
                        self.log(format!(
                            "已打开场景   {}    ·    {} 个对象",
                            self.doc.name,
                            self.doc.nodes.len()
                        ));
                    }
                    Ok(_) => self.error("场景无有效对象。"),
                    Err(e) => self.error(e.to_string()),
                }
            }
            Some("modelSaved") => {
                if message["projectRoot"].as_str().map(std::path::Path::new)
                    == Some(self.doc.project_root.as_path()) && !self.session.assets.embedded
                {
                    self.session.thumbnails.changed(&[]);
                    self.session.models.changed(&[]);
                    self.refresh_assets();
                }
            }
            Some("dialogClosed") => {
                self.finish_busy(req_id);
                self.apply_preferences(message["preferences"].take(), cx);
                if let Ok(labels) = serde_json::from_value(message["layerLabels"].take()) {
                    self.doc.layer_labels = labels;
                }
                if let Some(text) = message["message"].as_str().filter(|text| !text.is_empty()) {
                    self.log(text);
                }
            }
            Some("assetMenu") => {
                self.finish_busy(req_id);
                self.session.assets.configs =
                    serde_json::from_value(message["configs"].take()).unwrap_or_default();
                self.session.assets.config = 0;
                if self.session.assets.configs.is_empty() {
                    self.error(
                        "未找到配置模板，请先为数据资产类添加 [AssetMenu] 特性。",
                    );
                } else {
                    self.begin_asset(project::NewAsset::Config);
                }
            }
            Some("clipboard") => {
                self.finish_busy(req_id);
                if message["objects"] == true { self.session.copied = true; }
                else { self.session.component_copied = true; }
                self.log(message["message"].as_str().unwrap_or("已复制"));
            }
            Some("componentMenu") => {
                self.finish_busy(req_id);
                // The user can dismiss the popup while scripts are being scanned.
                if self.editing(Field::Component) {
                    self.session.picker = ui::picker::Picker::new(
                        serde_json::from_value(message["scripts"].take()).unwrap_or_default(),
                    );
                    self.filter_components();
                }
            }
            Some("changed") => {
                if self.session.director.open && !self.session.playing && message["message"].is_null() {
                    self.refresh_director();
                }
                self.close_diagnostics();
                self.session.perf.inspection=None;
                self.dismiss_media();
                self.session.anchor_picker = false;
                self.session.gesture = None;
                self.session.ui_rect = None;
                if let Some(ortho) = message["ortho"].as_bool() {
                    self.doc.ortho = ortho;
                }
                self.session.slider = None;
                self.finish_busy(req_id);
                self.session.text = None;
                self.scrub = None;
                self.entry = None;
                self.history(&message);
                let index = message["id"].as_u64().unwrap_or(0) as usize;
                match serde_json::from_value::<Vec<document::Node>>(message["nodes"].take()) {
                    Ok(nodes) if index < nodes.len() => {
                        if self.doc.id != index
                            || nodes[index].components != self.doc.nodes[index].components
                        {
                            self.session.folded.clear();
                        }
                        let added = self.doc.id == index
                            && nodes[index].components.len()
                                > self.doc.nodes[index].components.len();
                        if self.doc.id != index {
                            self.session.views.on_selection();
                            self.inspector = gpui::ScrollHandle::new();
                        }
                        self.doc.references = serde_json::from_value(message["references"].take())
                            .unwrap_or_default();
                        self.doc.replace_nodes(nodes, index);
                        if self.session.pinned_inspector.is_some_and(|key| !self.doc.nodes.iter().any(|n| n.view_key == key)) {
                            self.session.pinned_inspector = None;
                        }
                        if let Some(ids) = message["ids"].as_array().filter(|ids| ids.len() > 1) {
                            self.doc.group = ids
                                .iter()
                                .filter_map(Value::as_u64)
                                .map(|i| i as usize)
                                .filter(|&i| i < self.doc.nodes.len())
                                .collect();
                            self.sync_selection();
                        }
                        if message["skySettings"] == true || (added && self.doc.group.is_empty()
                            && self.doc.nodes[index].components.last().is_some_and(|c| c == "EnvironmentComponent"))
                        {
                            self.wide = false;
                            self.session.selected_asset = None;
                            self.set_detail_filter(String::new());
                            if let Some(slot) = self.doc.nodes[index].components.iter()
                                .position(|name| name == "EnvironmentComponent")
                            {
                                self.session.folded.remove(&(slot + 2));
                                self.session.reveal_environment = true;
                            }
                        } else if added {
                            self.inspector.scroll_to_bottom();
                        }
                        self.reveal();
                        if let Some(path) = message["assetPath"].as_str() {
                            self.created_asset(std::path::Path::new(path), cx);
                            return;
                        }
                        self.log(
                            message["message"]
                                .as_str()
                                .map(str::to_owned)
                                .unwrap_or_else(|| {
                                    format!("场景已更新    ·    {}", self.doc.nodes[index].name)
                                }),
                        );
                    }
                    _ => self.error("无效的场景更新。"),
                }
            }
            Some("nodeUpdated") => {
                if self.session.director.open && !self.session.playing && message["background"]!=true {
                    self.refresh_director();
                }
                if !self.session.playing && message["background"]!=true { self.close_diagnostics(); }
                self.session.perf.inspection=None;
                let background = message["background"] == true;
                let reconcile = message["reconcile"].as_bool().unwrap_or(false);
                if background {
                    // A background save must not change the current asset, group or focus.
                    if let Some(note) = message["message"].as_str() {
                        self.log(note);
                    }
                } else if reconcile {
                    self.session.gesture = None;
                    self.scrub = None;
                    self.entry = None;
                } else {
                    self.dismiss_media();
                    self.session.anchor_picker = false;
                    self.session.gesture = None;
                    self.session.ui_rect = None;
                    self.session.slider = None;
                    self.finish_busy(req_id);
                    self.session.text = None;
                    self.scrub = None;
                    self.entry = None;
                }
                let compact = if message.get("flags").is_some() {
                    Some(self.doc.apply_flags(message["flags"].take()))
                } else if message.get("states").is_some() {
                    Some(self.doc.apply_states(message["states"].take()))
                } else if message.get("layers").is_some() {
                    Some(self.doc.apply_layers(message["layers"].take()))
                } else {
                    None
                };
                if compact == Some(false) {
                    self.request(json!({"op":"refreshDocument"}));
                    return;
                }
                if let Some(ortho) = message["ortho"].as_bool() {
                    self.doc.ortho = ortho;
                }
                self.history(&message);
                if let Ok(refs) = serde_json::from_value::<
                    std::collections::HashMap<String, Vec<String>>,
                >(message["references"].take())
                {
                    self.doc.references.extend(refs);
                }
                let mut applied = compact.is_some();
                if let Some(updates) = message["updates"].as_array_mut() {
                    for mut entry in updates.drain(..) {
                        let Some(idx) = entry["id"].as_u64().map(|n| n as usize) else {
                            continue;
                        };
                        if let Ok(node) =
                            serde_json::from_value::<document::Node>(entry["node"].take())
                            && idx < self.doc.nodes.len()
                        {
                            if idx == self.doc.id {
                                let old = &self.doc.nodes[idx];
                                if node.components != old.components {
                                    self.session.folded.clear();
                                    if !background && !reconcile
                                        && node.components.len() > old.components.len()
                                    {
                                        self.inspector.scroll_to_bottom();
                                    }
                                }
                                // A hot reload can remove or reorder fields while
                                // a text edit or slider drag is still in progress.
                                let field = self.session.text.as_ref().and_then(|text| match text.field {
                                    Field::Property(i, j) => Some((i, j)),
                                    _ => None,
                                }).or_else(|| self.session.slider.as_ref().map(|d| (d.component, d.field)));
                                if field.is_some_and(|(i, j)| !old.same_field(&node, i, j)) {
                                    self.cancel_inspector_input();
                                }
                            }
                            self.doc.update_node(idx, node);
                            applied = true;
                        }
                    }
                }
                if !reconcile && !background
                    && applied
                    && let Some(index) = message["id"]
                        .as_u64()
                        .map(|n| n as usize)
                        .filter(|&i| i < self.doc.nodes.len())
                {
                    if self.doc.id != index {
                        self.session.folded.clear();
                        self.session.views.on_selection();
                        self.inspector = gpui::ScrollHandle::new();
                    }
                    // History restores the original active object even when
                    // the changed node was selected as part of another group.
                    if self.doc.id != index || message["resetSelection"] == true {
                        self.doc.select(index);
                    }
                    if let Some(ids) = message["ids"].as_array().filter(|ids| ids.len() > 1) {
                        self.doc.group = ids
                            .iter()
                            .filter_map(Value::as_u64)
                            .map(|i| i as usize)
                            .filter(|&i| i < self.doc.nodes.len())
                            .collect();
                        self.sync_selection();
                    }
                    self.reveal();
                    self.log(
                        message["message"]
                            .as_str()
                            .map(str::to_owned)
                            .unwrap_or_else(|| {
                                format!("场景已更新    ·    {}", self.doc.nodes[index].name)
                            }),
                    );
                }
            }
            Some("visibility") => {
                self.session.hidden = message["ids"].as_array().into_iter().flatten()
                    .filter_map(|v| v.as_u64().map(|id| id as usize)).collect();
                self.session.isolated = message["isolated"].as_bool().unwrap_or(false);
            }
            Some("moved") => {
                for update in message["updates"].as_array().into_iter().flatten() {
                    if let Some(index) = update["id"].as_u64()
                        && let Some(node) = self.doc.nodes.get_mut(index as usize)
                        && let Ok(values) = serde_json::from_value::<[f32;9]>(update["values"].clone()) {
                        node.state.values = values;
                    }
                }
                self.history(&message);
            }
            Some("history") => self.history(&message),
            Some("runtimeDiagnostics") => {
                if self.finish_busy(req_id) && self.session.profiling && self.session.review.is_none() {
                    match serde_json::from_value(message) {
                        Ok(page)=>self.session.perf.diagnostics=Some(page),
                        Err(error)=>self.error(format!("无法读取运行诊断  {error}")),
                    }
                }
            }
            Some("directorState") => {
                if req_id.is_some() { self.finish_busy(req_id); }
                if !self.session.playing {
                    match serde_json::from_value(message) {
                        Ok(page) => self.session.director.update(page),
                        Err(error) => self.error(format!("无法读取布景面板  {error}")),
                    }
                }
            }
            Some("scenePerformance") => {
                if self.finish_busy(req_id) && !self.session.playing {
                    match serde_json::from_value(message) {
                        Ok(report)=>self.session.perf.inspection=Some(report),
                        Err(error)=>self.error(format!("无法读取场景体检结果  {error}")),
                    }
                }
            }
            Some("profile") if self.session.profiling && self.session.review.is_none() => {
                if let Ok(mut incoming)=serde_json::from_value::<Profile>(message) {
                    self.session.perf.last_seen=incoming.timeline.last().map(|f|f.id);
                    if !self.session.profile.as_ref().is_some_and(|p|p.selected.is_some()) {
                        self.session.perf.capture(&mut incoming);
                    }
                    if let Some(p)=self.session.profile.as_mut(){p.merge(incoming)}
                    else {self.session.profile=Some(incoming)}
                }
            }
            Some("scriptEditor") => self.script_editor_result(&message),
            Some("diagnosticsClean") => {
                self.session.logs.retain(|entry| !entry.diagnostic);
                self.session.log_view.total_errors = 0;
            }
            Some("diagnostics") => {
                self.display_bottom(true);
                if self.editing(Field::LogSearch) { self.session.text = None; }
                self.session.logs.retain(|entry| !entry.diagnostic);
                self.session.log_view.query.clear();
                self.session.log_view.filter = debug_tools::Filter::All;
                let issues = message["issues"].as_array().map_or(&[][..], Vec::as_slice);
                let total = message["total"].as_u64().unwrap_or(issues.len() as u64) as usize;
                self.session.log_view.total_errors = total;
                if let Some(ms) = message["ms"].as_f64() {
                    self.finish_busy(req_id);
                    self.log(debug_tools::diagnostic_summary(
                        message["count"].as_u64().unwrap_or_default(), total, issues.len(), ms));
                }
                for issue in issues.iter().rev() {
                    let path = PathBuf::from(issue["file"].as_str().unwrap_or_default());
                    let line = issue["line"].as_u64().unwrap_or(1) as usize;
                    let name = path.strip_prefix(&self.doc.project_root).unwrap_or(&path);
                    self.error(format!(
                        "{}:{}    {}",
                        name.display(),
                        line,
                        issue["message"].as_str().unwrap_or_default()
                    ));
                    let entry = self.session.logs.last_mut().unwrap();
                    entry.diagnostic = true;
                    if path.is_absolute() {
                        entry.location = Some((path, line));
                    }
                }
            }
            Some("worldState") => self.world_state(message),
            Some("linkedFiles") => self.queue_linked_assets(&mut message, cx),
            Some("assetOrganized") => {
                if self.finish_busy(req_id) { self.asset_organized(&message); }
            }
            Some("syncWarning") => self.error(message["message"].as_str().unwrap_or_default()),
            Some("workbooks") => {
                self.refresh_assets();
                if let Some(error) = message["error"].as_str() {
                    self.error(format!("Assets/Xlsx  ·  {error}"));
                } else if let Some(count) = message["count"].as_u64().filter(|n| *n > 0) {
                    self.log(format!("已更新 {count} 张配置表及 C# 查询代码。"));
                }
            }
            Some("log") => self.log(message["message"].as_str().unwrap_or_default()),
            Some("cursorLock") => {
                let locked = message["locked"].as_bool().unwrap_or_default();
                self.session.cursor.request(locked);
                if self.accepts_game_input() {
                    self.session.cursor.capture(&self.viewport);
                }
            }
            Some("playHierarchy") => {
                match serde_json::from_value::<document::PlayHierarchy>(message.take()) {
                    Ok(tree) => {
                        let remapped = self.doc.play_revision() != Some(tree.revision);
                        let selected = self.doc.id;
                        let was_persistent = self.doc.persistent_root(selected);
                        if remapped {
                            self.session.hierarchy_drag = None;
                        }
                        if selected != tree.id as usize || (remapped && self.doc.runtime_only_selection()) {
                            self.cancel_inspector_input();
                            self.session.folded.clear();
                            self.inspector = gpui::ScrollHandle::new();
                        }
                        self.doc.play_hierarchy(tree);
                        if selected != self.doc.id || was_persistent != self.doc.persistent_root(selected) {
                            self.reveal();
                        }
                    }
                    Err(e) => self.error(format!("无法更新运行场景层级，{e}")),
                }
            }
            Some("mode") => {
                self.session.perf.diagnostics=None;
                self.session.perf.inspection=None;
                self.finish_busy(req_id);
                self.release_keys();
                self.cancel_inspector_input();
                let state = &mut self.session;
                state.game_released = false;
                state.playing = message["playing"].as_bool().unwrap_or(false);
                if !state.playing { state.skipped_edits.clear(); }
                if state.playing { state.pinned_inspector = None; }
                state.paused = message["paused"].as_bool().unwrap_or(false);
                state.blueprint_banner = message["blueprintBanner"].as_str().map(str::to_owned);
                state.game = message["game"].as_bool().unwrap_or(false);
                if !state.game || !state.playing || state.paused {
                    state.cursor.request(false);
                } else {
                    state.cursor.capture(&self.viewport);
                }
                if state.playing {
                    self.recovery_prompt = None;
                }
                let caption = if state.paused {
                    "已暂停"
                } else if state.playing {
                    "正在运行"
                } else if state.game {
                    "游戏视图"
                } else {
                    "场景视图"
                };
                self.log(caption);
                if !self.session.playing && std::mem::take(&mut self.session.restart) {
                    self.start_play();
                }
            }
            Some("selected") => {
                self.session.views.on_selection();
                self.dismiss_media();
                self.session.selected_asset = None;
                self.session.anchor_picker = false;
                self.session.slider = None;
                if let Some(id) = message["id"]
                    .as_u64()
                    .map(|n| n as usize)
                    .filter(|&id| id < self.doc.nodes.len())
                {
                    self.finish_scrub();
                    self.entry = None;
                    if id != self.doc.id {
                        self.session.folded.clear();
                        self.inspector = gpui::ScrollHandle::new();
                    }
                    self.doc.select(id);
                    if let Some(ids) = message["ids"].as_array().filter(|ids| ids.len() > 1) {
                        self.doc.group = ids.iter().filter_map(|v| v.as_u64().map(|i| i as usize))
                            .filter(|&i| i < self.doc.nodes.len()).collect();
                    }
                    self.reveal();
                }
            }
            Some("built") => {
                self.finish_busy(req_id);
                self.log(format!(
                    "已导出游戏   {}",
                    message["path"].as_str().unwrap_or_default()
                ));
            }
            Some("saved") => {
                self.finish_saving(req_id);
                self.recovery_prompt = None;
                self.history(&message);
                self.doc.path = PathBuf::from(message["path"].as_str().unwrap_or_default());
                let root = PathBuf::from(message["projectRoot"].as_str().unwrap_or_default());
                let refresh_root = self.doc.project_root != root || root.as_os_str().is_empty();
                self.doc.project_root = root;
                self.doc.project_file =
                    PathBuf::from(message["projectFile"].as_str().unwrap_or_default());
                self.doc.project_explicit = message["projectExplicit"].as_bool().unwrap_or(false);
                self.prepare_workbenches(cx);
                if self.doc.project_explicit && !self.doc.project_file.as_os_str().is_empty() {
                    self.last_scene_path = self.doc.project_file.to_string_lossy().into_owned();
                } else if !self.doc.path.as_os_str().is_empty() {
                    self.last_scene_path = self.doc.path.to_string_lossy().into_owned();
                }
                if refresh_root {
                    self.doc.layer_labels.clear();
                    self.session.assets.load(&self.doc);
                    self.session.selected_asset = None;
                } else {
                    self.refresh_assets();
                }
                self.log(format!("已保存   {}", self.doc.path.display()));
                if std::mem::take(&mut self.open_after_save) {
                    if self.doc.dirty() {
                        self.error("保存后场景又有修改，请重新打开完整编辑器。");
                    } else {
                        self.launch_classic();
                    }
                }
            }
            Some("stats") => {
                if !self.loading
                    && !self.doc.nodes.is_empty()
                    && self.viewport.matches_frame(
                        message["width"].as_i64().unwrap_or(0),
                        message["height"].as_i64().unwrap_or(0),
                    )
                {
                    self.has_frame = true;
                    self.auto_restarts = 0;
                }
                self.session.handles =
                    serde_json::from_value(message["handles"].take()).unwrap_or_default();
                self.session.ui_rect = serde_json::from_value(message["uiRect"].take()).ok();
                let fps_sample = message["fpsSample"].as_bool().unwrap_or(true);
                self.fps = message["fps"].as_u64().unwrap_or(0);
                if fps_sample
                    || (!self.live
                        && !self.session.playing
                        && !self.session.profiling)
                {
                    self.displayed_fps = self.fps;
                }
                self.stats = format!(
                    "{} × {}    {} 批次    {} 三角形",
                    message["width"], message["height"], message["draws"], message["triangles"]
                );
                if self.displayed_fps > 0 {
                    self.stats.push_str(&format!("    {} FPS", self.displayed_fps));
                }
            }
            Some("mediaError") => {
                if self.selected_media().and_then(|entry| entry.path.to_str())
                    == message["path"].as_str()
                {
                    self.dismiss_media();
                    self.error(format!(
                        "无法打开预览   {}",
                        message["message"].as_str().unwrap_or_default()
                    ));
                }
            }
            Some("backupError") => {
                self.error(message["message"].as_str().unwrap_or("场景备份失败"))
            }
            Some("error") => {
                let matched_busy = self.finish_busy(req_id);
                let _matched_load = self.finish_loading(req_id);
                let matched_save = self.finish_saving(req_id);
                if matched_busy && self.editing(Field::Component) {
                    self.session.text = None;
                }
                if matched_save {
                    self.open_after_save = false;
                    self.close_after_save = false;
                }
                self.error(message["message"].as_str().unwrap_or("渲染出错"));
                if matched_busy
                    && let Some((kind, value)) = self.session.assets.pending.take()
                {
                    self.begin_text(Field::NewAsset(kind), value);
                }
            }
            Some("disconnected") => {
                self.session.world = world::World::default();
                self.session.tiles = tiles::Brush::default();
                self.dismiss_media();
                self.release_keys();
                self.cancel_inspector_input();
                self.has_frame = false;
                self.disconnected = true;
                self.close_after_save = false;
                self.open_after_save = false;
                self.saving = false;
                self.session.busy = false;
                self.session.playing = false;
                self.session.paused = false;
                self.session.game = false;
                self.loading = false;
                self.reqs.clear_all();
                if self.check.is_none() && self.benchmark.is_none() && self.auto_restarts == 0 {
                    self.auto_restarts = 1;
                    let hint = if self.doc.dirty() {
                        "（如有未保存更改，重启后请检查自动备份恢复）"
                    } else {
                        ""
                    };
                    self.error(format!("渲染进程意外关闭，正在自动重启…{hint}"));
                    cx.spawn(async move |this, cx| {
                        cx.background_executor()
                            .timer(Duration::from_millis(400))
                            .await;
                        let _ = this.update(cx, |s, cx| {
                            if s.disconnected {
                                s.restart_bridge(cx);
                                cx.notify();
                            }
                        });
                    })
                    .detach();
                } else {
                    self.error("渲染进程已关闭，可点击「重启渲染器」重新启动。");
                }
            }
            _ => {}
        }
    }

    fn reveal(&mut self) {
        self.session.hierarchy_collapsed = false;
        self.doc.reveal_scene();
        if !self.doc.filter.is_empty() && !self.doc.rows().iter().any(|row| row.0 == self.doc.id) {
            self.doc.set_filter(String::new());
        }
        if let Some(i) = self.doc.rows().iter().position(|row| row.0 == self.doc.id) {
            let offset = self.doc.scene_divider().map_or(0, |split| if i < split { 1 } else { 2 });
            self.tree.scroll_to_item(i + offset, ScrollStrategy::Nearest);
        }
    }

    fn select(&mut self, index: usize) {
        self.choose_nodes(index, false, false);
    }

    fn inspector_ready(&self) -> bool {
        !self.loading && !self.saving && !self.session.busy && !self.disconnected
    }

    fn cancel_inspector_input(&mut self) {
        self.entry = None;
        self.scrub = None;
        self.session.slider = None;
        self.session.anchor_picker = false;
        self.session.hierarchy_drag = None;
        self.session.text = None;
    }

    fn choose_nodes(&mut self, index: usize, toggle: bool, range: bool) {
        if self.loading || self.session.busy || index >= self.doc.nodes.len() {
            return;
        }
        if self.hold_world_draft() {return;}
        self.exit_world();
        self.exit_tiles();
        self.finish_scrub();
        self.session.anchor_picker = false;
        self.entry = None;
        self.session.text = None;
        self.session.handles.clear();
        self.session.ui_rect = None;
        if index != self.doc.id {
            self.session.folded.clear();
            self.inspector = gpui::ScrollHandle::new();
        }
        self.doc.extend(index, toggle, range);
        self.sync_selection();
    }
    fn sync_selection(&mut self) {
        self.session.views.on_selection();
        self.dismiss_media();
        self.session.selected_asset = None;
        self.post_object(json!({"op":"select","id":self.doc.id,"ids":self.doc.ids()}));
    }

    // Reject stale multi-selection indices after undo, reload or hierarchy edits.
    fn attach_view_keys(&self, data: &mut Value) {
        if !self.session.playing && let Some(ids) = data["ids"].as_array() {
            let keys: Vec<_> = ids.iter().map(|id| id.as_u64()
                .and_then(|i| self.doc.nodes.get(i as usize)).map_or(0,|n|n.view_key)).collect();
            data["viewKeys"] = json!(keys);
        }
    }

    fn post_object(&self, mut data: Value) {
        if data["op"] == "edit" { self.attach_view_keys(&mut data); }
        if let Some(revision) = self.doc.play_revision() {
            data["playRevision"] = json!(revision);
        }
        self.viewport.post(data);
    }

    fn sync(&mut self, record: bool) {
        let state = self.doc.nodes[self.doc.id].state;
        if record {
            self.doc.dirty = true;
        }
        self.post_object(json!({"op":"edit","id":self.doc.id, "values":state.values,"enabled":state.enabled,"record":record}));
    }

    fn change(&mut self, update: impl FnOnce(&mut Transform)) {
        let state = &mut self.doc.nodes[self.doc.id].state;
        let before = *state;
        update(state);
        if *state != before {
            self.sync(true);
        }
    }

    fn start_play(&mut self) {
        self.dismiss_media();
        if self.preferences.clear_on_play {
            self.session.logs.clear();
            self.session.log_view.total_errors = 0;
        }
        self.request(json!({"op":"play"}));
    }

    fn post_with_req_id(&self, mut data: Value, id: u64) {
        if let Some(obj) = data.as_object_mut() {
            obj.insert("reqId".into(), json!(id));
        }
        self.viewport.post(data);
    }

    fn request(&mut self, mut data: Value) {
        if !self.session.playing && matches!(data["op"].as_str(), Some("layer" | "undo" | "redo")) {
            data["layerUpdates"] = json!(true);
        }
        if !self.session.playing && matches!(data["op"].as_str(), Some("enabled" | "reset" | "undo" | "redo")) {
            data["stateUpdates"] = json!(true);
        }
        if !self.session.playing && matches!(data["op"].as_str(), Some("property" | "undo" | "redo")) {
            data["flagUpdates"] = json!(true);
        }
        if (matches!(data["op"].as_str(), Some("property" | "attachScript")) ||
            (data["op"] == "createAsset" && data["type"] == "scriptAttach"))
            && !self.doc.group.is_empty() && data.get("ids").is_none() {
            data["ids"] = json!(self.doc.ids());
        }
        if matches!(data["op"].as_str(),
            Some("copyObjects" | "copyComponent" | "attachScript" | "pasteComponentValues" | "resetProperty"
                | "layer" | "property" | "enabled" | "reset"
                | "resetComponent" | "removeComponent" | "applyComponentPreset")) {
            self.attach_view_keys(&mut data);
        }
        // A late inspector request must never fall through to the saved scene
        // if the simulation has already exited on the bridge.
        if self.session.playing && matches!(data["op"].as_str(),
            Some("property" | "enabled" | "persistent" | "layer" | "anchorPreset" | "keepTransforms" | "keepPlayEdits"))
        {
            data["play"] = json!(true);
            if let Some(revision) = self.doc.play_revision() {
                data["playRevision"] = json!(revision);
            }
        }
        let id = self.reqs.start_busy();
        self.session.busy = true;
        self.post_with_req_id(data, id);
    }

    pub fn load_request(&mut self, data: Value) {
        let id = self.reqs.start_loading();
        self.loading = true;
        self.post_with_req_id(data, id);
    }

    fn save_copy(&mut self, path: PathBuf, overwrite: bool) {
        self.status = "正在保存场景…".into();
        let id = self.reqs.start_saving();
        self.saving = true;
        self.post_with_req_id(
            json!({"op":"save","path":path,"overwrite":overwrite}),
            id,
        );
    }

    fn finish_scrub(&mut self) {
        if let Some(scrub) = self.scrub.take()
            && !scrub.changed
        {
            self.entry = Some((scrub.axis, String::new()));
        }
    }
}

fn main() {
    diagnostics::install();
    let mut args = std::env::args().skip(1);
    let mut path = args.next().unwrap_or_default();
    let input = std::path::Path::new(&path);
    if path == "--model-studio" || (model_studio::supported(input) && input.is_file()) {
        let command = if path == "--model-studio" {
            let project = args.next().unwrap_or_default();
            viewport::bridge().map(|mut cmd| {
                cmd.arg(&path).arg(project).args(args);
                cmd
            })
        } else {
            model_studio::standalone(input)
        };
        match command.and_then(|mut cmd| cmd.status()) {
            Ok(status) => std::process::exit(status.code().unwrap_or(1)),
            Err(error) => {
                eprintln!("无法启动模型工作台。{error}");
                std::process::exit(1);
            }
        }
    }
    if path == "--mcp" {
        // The stdio server must not create a GPUI window or write startup text.
        match viewport::bridge().and_then(|mut cmd| cmd.arg("--mcp").status()) {
            Ok(status) => std::process::exit(status.code().unwrap_or(1)),
            Err(error) => {
                eprintln!("无法启动淬光 MCP 服务。{error}");
                std::process::exit(1);
            }
        }
    }
    let benchmark = if path == "--check-motion" {
        let folder = PathBuf::from(
            args.next()
                .expect("--check-motion requires a new output directory"),
        );
        path = args.next().unwrap_or_default();
        Some(motion::Motion::new(folder))
    } else {
        None
    };
    let check = if path == "--check" || path == "--check-editor" {
        let editor = path == "--check-editor";
        let folder = PathBuf::from(
            args.next()
                .expect("--check requires a new output directory"),
        );
        if let Some(parent) = folder.parent() {
            std::fs::create_dir_all(parent).unwrap();
        }
        std::fs::create_dir(&folder).expect("检查输出必须使用新目录");
        path = args.next().unwrap_or_default();
        Some(Check {
            editor,
            folder,
            stage: 0,
            since: std::time::Instant::now(),
            original_count: 0,
            layer_pair: [0; 2],
            original_path: path.clone(),
            tested_assets: false,
            expected: None,
            peak_rows: 0,
        })
    } else {
        None
    };
    application().run(move |cx: &mut App| {
        cx.on_window_closed(|cx, _| {
            if cx.windows().is_empty() {
                cx.quit();
            }
        })
        .detach();
        if check.is_none()
            && benchmark.is_none()
            && matches!(path.as_str(), "" | "--hub" | "--new-project")
        {
            hub::open(cx, path == "--new-project");
        } else {
            let input = std::path::Path::new(&path);
            if check.is_none()
                && benchmark.is_none()
                && (input.is_dir()
                    || input
                        .extension()
                        .is_some_and(|e| e.eq_ignore_ascii_case("cgproject")))
            {
                match hub::project_file(input) {
                    Ok(file) => path = file.to_string_lossy().into_owned(),
                    Err(e) => return hub::open_with_message(cx, false, e),
                }
            }
            open_editor(cx, path, check, benchmark).detach_and_log_err(cx);
        }
    });
}

fn open_editor(
    cx: &mut App,
    path: String,
    check: Option<Check>,
    benchmark: Option<motion::Motion>,
) -> gpui::Task<gpui::Result<gpui::WindowHandle<Studio>>> {
    open_scene_window(cx, path, check, benchmark, None)
}

fn open_scene_window(
    cx: &mut App,
    path: String,
    check: Option<Check>,
    benchmark: Option<motion::Motion>,
    scene: Option<PathBuf>,
) -> gpui::Task<gpui::Result<gpui::WindowHandle<Studio>>> {
    let mut bounds = Bounds::centered(None, size(px(1540.), px(942.)), cx);
    if benchmark.is_some() {
        // Include the menu, main toolbar, viewport tabs/tools and footer. Avoid clamping
        // the benchmark target to the desktop's smaller work area.
        bounds = Bounds::centered_at(bounds.center(), size(px(1920.), px(1248.)));
    }
    cx.open_window(
        WindowOptions {
            window_bounds: Some(WindowBounds::Windowed(bounds)),
            window_min_size: Some(size(px(1100.), px(680.))),
            titlebar: Some(TitlebarOptions {
                title: Some("淬光 Studio     /     场景编辑器".into()),
                appears_transparent: true,
                ..Default::default()
            }),
            focus: check.is_none() && benchmark.is_none(),
            ..Default::default()
        },
        move |window, cx| cx.new(|cx| Studio::new(window, cx, path, check, benchmark, scene)),
    )
}

#[cfg(test)]
mod tests {
    use super::{ReqTracker, Session};

    #[test]
    fn docked_panels_leave_room_for_the_viewport_after_resize() {
        let mut panels = Session::default();
        (panels.outliner, panels.right, panels.bottom) = (800., 1100., 820.);
        panels.fit_panels(1100., 680.);
        assert_eq!((panels.outliner, panels.right, panels.bottom), (330., 520., 290.));
        (panels.outliner, panels.right, panels.bottom) = (-15., -1., 0.);
        panels.fit_panels(1540., 942.);
        assert_eq!((panels.outliner, panels.right, panels.bottom), (150., 300., 186.));
    }

    #[test]
    fn background_notifications_never_clear_foreground_requests() {
        let mut reqs = ReqTracker::new(Some(1));
        // Background error (reqId = None) or stale id must not clear loading
        assert!(!reqs.finish_loading(None));
        assert!(!reqs.finish_loading(Some(99)));
        assert!(reqs.finish_loading(Some(1)));

        let busy_id = reqs.start_busy();
        let save_id = reqs.start_saving();
        assert_ne!(busy_id, save_id);
        // Background error / build / backup / workbook notification without matching reqId
        assert!(!reqs.finish_busy(None));
        assert!(!reqs.finish_saving(None));
        assert!(!reqs.finish_busy(Some(save_id)));
        assert!(!reqs.finish_saving(Some(busy_id)));
        // Exact matching reqId clears only its own foreground state
        assert!(reqs.finish_busy(Some(busy_id)));
        assert!(!reqs.finish_busy(Some(busy_id)));
        assert!(reqs.finish_saving(Some(save_id)));
    }
}
