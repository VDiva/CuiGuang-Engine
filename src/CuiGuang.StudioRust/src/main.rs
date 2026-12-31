#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod asset_menu;
mod checks;
mod classic;
mod commands;
mod document;
mod flight;
mod handles;
mod hub;
mod input;
mod motion;
mod native_menu;
mod object_menu;
mod preferences;
mod project;
mod recovery;
mod slider;
mod source;
mod ui;
mod viewport;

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

#[derive(serde::Deserialize)]
struct Profile {
    samples: Vec<f64>,
    mean: f64,
    p95: f64,
    simulation: f64,
    render: f64,
}

struct Source {
    path: PathBuf,
    line: usize,
    lines: Vec<String>,
    scroll: UniformListScrollHandle,
}

struct LogEntry {
    failed: bool,
    text: String,
    location: Option<(PathBuf, usize)>,
}

struct Studio {
    viewport: Viewport,
    focus: FocusHandle,
    tree: UniformListScrollHandle,
    inspector: gpui::ScrollHandle,
    doc: Document,
    status: String,
    stats: String,
    fps: u64,
    failed: bool,
    loading: bool,
    has_frame: bool,
    opening: String,
    saving: bool,
    classic: Option<classic::Editor>,
    open_after_save: bool,
    close_after_save: bool,
    preferences: Preferences,
    backup_timer: Option<gpui::Task<()>>,
    session: Session,
    grid: bool,
    wire: bool,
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
    restart: bool,
    orbit: bool,
    context_click: Option<Point<Pixels>>,
    playing: bool,
    paused: bool,
    ortho: bool,
    before_2d: Option<(bool, bool)>,
    flight: flight::Flight,
    game: bool,
    busy: bool,
    tool: Tool,
    axis: Option<usize>,
    handles: Vec<handles::Segment>,
    ui_rect: Option<handles::UiRect>,
    snap: bool,
    gesture: Option<Gesture>,
    slider: Option<slider::Drag>,
    console: bool,
    logs: Vec<LogEntry>,
    source: Option<Source>,
    profiling: bool,
    profile: Option<Profile>,
    assets: project::Browser,
    component_button: std::rc::Rc<std::cell::Cell<Bounds<Pixels>>>,
    picker: ui::picker::Picker,
    folded: std::collections::HashSet<usize>,
    anchor_picker: bool,
    text: Option<TextEdit>,
    bottom: f32,
    left: f32,
    right: f32,
    resize: Option<(u8, f32, f32)>,
    held: std::collections::HashSet<String>,
    selected_asset: Option<usize>,
    copied: Option<Vec<usize>>,
    hierarchy_drag: Option<(usize, Point<Pixels>)>,
}

impl Session {
    const DEFAULT_LAYOUT: (f32, f32, f32) = (230., 310., 192.);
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
    fn new(
        window: &mut Window,
        cx: &mut Context<Self>,
        path: String,
        check: Option<Check>,
        benchmark: Option<motion::Motion>,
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
        cx.spawn(async move |this, cx| {
            while let Ok(message) = events.recv().await {
                if message["kind"] == "contextPicked" {
                    let hit = message["id"].as_u64().map(|id| id as usize);
                    let _ = editor.update(cx, |_, w, cx| {
                        let _ = this.update(cx, |s, cx| {
                            s.session.busy = false;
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
                        cx.notify();
                    })
                    .is_err()
                {
                    break;
                }
            }
        })
        .detach();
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
                s.session.slider = None;
                s.dismiss_component_picker(w, cx);
            }
        })
        .detach();
        viewport.post(json!({"op":"load", "path": path}));
        let (left, right, bottom) = Session::DEFAULT_LAYOUT;
        Self {
            opening: Self::scene_label(std::path::Path::new(&path)),
            has_frame: false,
            viewport,
            focus,
            check,
            tree: UniformListScrollHandle::new(),
            inspector: gpui::ScrollHandle::new(),
            doc: Document::default(),
            status: "正在准备渲染器…".to_string(),
            stats: String::new(),
            fps: 0,
            failed: false,
            loading: true,
            saving: false,
            classic: classic::Editor::detect(),
            open_after_save: false,
            close_after_save: false,
            preferences: Preferences::default(),
            backup_timer: None,
            session: Session {
                left,
                right,
                bottom,
                ..Default::default()
            },
            grid: false,
            wire: false,
            live: false,
            wide: benchmark.is_some(),
            benchmark,
            drag: None,
            scrub: None,
            entry: None,
        }
    }

    fn log(&mut self, text: impl Into<String>) {
        self.status = text.into();
        self.failed = false;
        if self.session.logs.len() >= 300 {
            self.session.logs.remove(0);
        }
        self.session.logs.push(LogEntry {
            failed: false,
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
        match message["kind"].as_str() {
            Some("loaded") => {
                self.release_keys();
                self.loading = false;
                self.session.busy = false;
                self.apply_preferences(message["preferences"].take(), cx);
                let is_2d = message["template"] == "2d";
                match serde_json::from_value::<Document>(message) {
                    Ok(doc) if !doc.nodes.is_empty() && doc.id < doc.nodes.len() => {
                        // The document arrives before Draw/Present. Retain the
                        // loading view until a matching stats acknowledgement.
                        self.has_frame = false;
                        self.stats.clear();
                        self.fps = 0;
                        self.session.handles.clear();
                        self.session.ui_rect = None;
                        self.doc = doc;
                        self.session.folded.clear();
                        self.inspector = gpui::ScrollHandle::new();
                        self.tree = UniformListScrollHandle::new();
                        self.reveal();
                        self.entry = None;
                        self.scrub = None;
                        self.session.gesture = None;
                        self.session.text = None;
                        self.session.copied = None;
                        self.session.selected_asset = None;
                        self.session.source = None;
                        self.session.game = false;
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
            Some("dialogClosed") => {
                self.session.busy = false;
                self.apply_preferences(message["preferences"].take(), cx);
                if let Some(text) = message["message"].as_str().filter(|text| !text.is_empty()) {
                    self.log(text);
                }
            }
            Some("assetMenu") => {
                self.session.busy = false;
                self.session.assets.configs =
                    serde_json::from_value(message["configs"].take()).unwrap_or_default();
                self.session.assets.config = 0;
                if self.session.assets.configs.is_empty() {
                    self.error(
                        "未找到配置模板，请先为 ScriptableObject 类添加 [CreateAssetMenu] 特性。",
                    );
                } else {
                    self.begin_asset(project::NewAsset::Config);
                }
            }
            Some("componentMenu") => {
                self.session.busy = false;
                // The user can dismiss the popup while scripts are being scanned.
                if self.editing(Field::Component) {
                    self.session.picker = ui::picker::Picker::new(
                        serde_json::from_value(message["scripts"].take()).unwrap_or_default(),
                    );
                    self.filter_components();
                }
            }
            Some("changed") => {
                self.dismiss_media();
                self.session.anchor_picker = false;
                self.session.gesture = None;
                self.session.ui_rect = None;
                if let Some(ortho) = message["ortho"].as_bool() {
                    self.doc.ortho = ortho;
                }
                self.session.slider = None;
                self.session.busy = false;
                self.session.text = None;
                self.session.copied = None;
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
                            self.inspector = gpui::ScrollHandle::new();
                        }
                        self.doc.references = serde_json::from_value(message["references"].take())
                            .unwrap_or_default();
                        self.doc.replace_nodes(nodes, index);
                        if let Some(ids) = message["ids"].as_array().filter(|ids| ids.len() > 1) {
                            self.doc.group = ids
                                .iter()
                                .filter_map(Value::as_u64)
                                .map(|i| i as usize)
                                .filter(|&i| i < self.doc.nodes.len())
                                .collect();
                            self.sync_selection();
                        }
                        if added {
                            self.inspector.scroll_to_bottom();
                        }
                        self.reveal();
                        if let Some(path) = message["assetPath"].as_str() {
                            self.created_asset(std::path::Path::new(path));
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
            Some("history") => self.history(&message),
            Some("profile") if self.session.profiling => {
                self.session.profile = serde_json::from_value(message).ok();
            }
            Some("scriptEditor") => self.script_editor_result(&message),
            Some("diagnostics") => {
                self.display_bottom(true);
                let issues = message["issues"].as_array().map_or(&[][..], Vec::as_slice);
                if let Some(ms) = message["ms"].as_f64() {
                    self.session.busy = false;
                    self.log(format!(
                        "已检查 {} 个脚本    ·    {} 条错误    ·    {:.0} ms",
                        message["count"],
                        issues.len(),
                        ms
                    ));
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
                    if path.is_absolute() {
                        self.session.logs.last_mut().unwrap().location = Some((path, line));
                    }
                }
            }
            Some("workbooks") => {
                self.refresh_assets();
                if let Some(error) = message["error"].as_str() {
                    self.error(format!("Assets/Xlsx  ·  {error}"));
                } else if let Some(count) = message["count"].as_u64().filter(|n| *n > 0) {
                    self.log(format!("已更新 {count} 张配置表及 C# 查询代码。"));
                }
            }
            Some("log") => self.log(message["message"].as_str().unwrap_or_default()),
            Some("mode") => {
                self.session.busy = false;
                self.release_keys();
                let state = &mut self.session;
                state.playing = message["playing"].as_bool().unwrap_or(false);
                state.paused = message["paused"].as_bool().unwrap_or(false);
                state.game = message["game"].as_bool().unwrap_or(false);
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
                self.dismiss_media();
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
                    self.reveal();
                }
            }
            Some("built") => {
                self.session.busy = false;
                self.log(format!(
                    "已导出游戏   {}",
                    message["path"].as_str().unwrap_or_default()
                ));
            }
            Some("saved") => {
                self.saving = false;
                self.history(&message);
                self.doc.path = PathBuf::from(message["path"].as_str().unwrap_or_default());
                let root = PathBuf::from(message["projectRoot"].as_str().unwrap_or_default());
                let refresh_root = self.doc.project_root != root || root.as_os_str().is_empty();
                self.doc.project_root = root;
                self.doc.project_file =
                    PathBuf::from(message["projectFile"].as_str().unwrap_or_default());
                self.doc.project_explicit = message["projectExplicit"].as_bool().unwrap_or(false);
                if refresh_root {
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
                }
                self.session.handles =
                    serde_json::from_value(message["handles"].take()).unwrap_or_default();
                self.session.ui_rect = serde_json::from_value(message["uiRect"].take()).ok();
                self.fps = message["fps"].as_u64().unwrap_or(0);
                self.stats = format!(
                    "{} × {}    {} 批次    {} 三角形",
                    message["width"], message["height"], message["draws"], message["triangles"]
                );
                if self.fps > 0 {
                    self.stats.push_str(&format!("    {} FPS", self.fps));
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
                if self.session.busy && self.editing(Field::Component) {
                    self.session.text = None;
                }
                self.session.busy = false;
                self.loading = false;
                self.saving = false;
                self.open_after_save = false;
                self.close_after_save = false;
                self.error(message["message"].as_str().unwrap_or("渲染出错"));
                if let Some((kind, value)) = self.session.assets.pending.take() {
                    self.begin_text(Field::NewAsset(kind), value);
                }
            }
            Some("disconnected") => {
                self.dismiss_media();
                self.release_keys();
                self.has_frame = false;
                self.close_after_save = false;
                self.saving = false;
                self.session.busy = false;
                self.loading = false;
                if !self.failed {
                    self.error("渲染进程已关闭，请重新启动编辑器。")
                }
            }
            _ => {}
        }
    }

    fn reveal(&mut self) {
        if !self.doc.filter.is_empty() && !self.doc.rows().iter().any(|row| row.0 == self.doc.id) {
            self.doc.set_filter(String::new());
        }
        if let Some(i) = self.doc.rows().iter().position(|row| row.0 == self.doc.id) {
            self.tree.scroll_to_item(i, ScrollStrategy::Nearest);
        }
    }

    fn select(&mut self, index: usize) {
        self.choose_nodes(index, false, false);
    }
    fn choose_nodes(&mut self, index: usize, toggle: bool, range: bool) {
        if self.loading || self.session.busy || index >= self.doc.nodes.len() {
            return;
        }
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
        self.dismiss_media();
        self.viewport
            .post(json!({"op":"select","id":self.doc.id,"ids":self.doc.ids()}));
    }

    fn sync(&mut self, record: bool) {
        let state = self.doc.nodes[self.doc.id].state;
        if record {
            self.doc.dirty = true;
        }
        self.viewport.post(json!({"op":"edit","id":self.doc.id, "values":state.values,"enabled":state.enabled,"record":record}));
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
        }
        self.request(json!({"op":"play"}));
    }

    fn request(&mut self, data: Value) {
        self.session.busy = true;
        self.viewport.post(data);
    }

    fn save_copy(&mut self, path: PathBuf, overwrite: bool) {
        self.status = "正在保存场景…".into();
        self.saving = true;
        self.viewport
            .post(json!({"op":"save","path":path,"overwrite":overwrite}));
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
    let mut args = std::env::args().skip(1);
    let mut path = args.next().unwrap_or_default();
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
            original_count: 0,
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
    let mut bounds = Bounds::centered(None, size(px(1540.), px(942.)), cx);
    if benchmark.is_some() {
        // Include the 128px of controls. Avoid clamping
        // the benchmark target to the desktop's smaller work area.
        bounds = Bounds::centered_at(bounds.center(), size(px(1920.), px(1208.)));
    }
    cx.open_window(
        WindowOptions {
            window_bounds: Some(WindowBounds::Windowed(bounds)),
            window_min_size: Some(size(px(1100.), px(680.))),
            titlebar: Some(TitlebarOptions {
                title: Some("淬光 Studio     /     场景编辑器".into()),
                ..Default::default()
            }),
            focus: check.is_none() && benchmark.is_none(),
            ..Default::default()
        },
        move |window, cx| cx.new(|cx| Studio::new(window, cx, path, check, benchmark)),
    )
}
