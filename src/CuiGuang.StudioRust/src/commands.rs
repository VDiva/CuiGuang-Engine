use super::*;
use gpui::{KeyUpEvent, MouseDownEvent};
use project::NewAsset;
use std::path::Path;
use windows_sys::Win32::Foundation::HWND;

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub enum Tool {
    Pan,
    #[default]
    Move,
    Rotate,
    Scale,
}

pub struct Gesture {
    pub start: Point<Pixels>,
    pub before: Transform,
    pub changed: bool,
    pub handle: handles::Hit,
    pub ui: Option<handles::UiDrag>,
}

#[derive(Clone, Copy)]
pub enum Menu {
    File,
    Edit,
    Create,
    Root,
    Components,
    Assets,
    AssetContext,
    Projects,
    Window,
    Help,
    Context,
}
#[derive(Clone, Copy, serde::Serialize)]
#[serde(rename_all = "lowercase")]
pub enum DialogPage {
    Build,
    Run,
    Project,
    Preferences,
}

#[derive(Clone, Copy)]
pub enum Action {
    Open,
    Project,
    Hub,
    NewProject,
    New,
    Save,
    SaveAs,
    Dialog(DialogPage),
    CloseWindow,
    ResetLayout,
    Guide,
    About,
    Backup,
    RestoreBackup,
    Classic,
    Import,
    Home,
    Focus,
    Align,
    Grid,
    Wire,
    Live,
    Undo,
    Redo,
    Enabled,
    Reset,
    Expand,
    Snap,
    Tool(Tool),
    Axis(usize),
    Create(&'static str),
    CreateChild(&'static str),
    CreateAsset(NewAsset),
    OpenAsset,
    ApplyAsset,
    MaterialInstance,
    CopyAssetPath,
    RevealAsset,
    Duplicate,
    Delete,
    Rename,
    InspectorRename,
    Remove(usize),
    Play,
    Stop,
    Pause,
    Step,
    View(bool),
    PlaneView,
    Projection,
    Bottom(bool),
    Diagnose,
    Profiler,
    ApplyPrefab,
    KeepTransforms(bool),
    RevertPrefab,
    RevealSource,
    OpenSource,
    CodeProject,
    SelectAll,
    Search,
    Refresh,
    Clear,
    Menu(Menu),
    Unparent,
    Copy,
    Paste,
    Demo,
    Reload,
}

fn confirm(window: &Window, text: &str) -> bool {
    let body = text.encode_utf16().chain(Some(0)).collect::<Vec<_>>();
    // SAFETY: the owner is live and body is a terminated string for this modal call.
    unsafe {
        MessageBoxW(
            viewport::native_id(window),
            body.as_ptr(),
            windows_sys::w!("淬光 Studio"),
            MB_OKCANCEL | MB_ICONINFORMATION,
        ) == IDOK
    }
}

impl Action {
    fn available_during_play(self) -> bool {
        use Action::*;
        matches!(
            self,
            Play | Pause
                | Guide
                | About
                | ResetLayout
                | CloseWindow
                | Hub
                | NewProject
                | Step
                | Stop
                | View(_)
                | Reload
                | Expand
                | Bottom(_)
                | Profiler
                | RevealSource
                | OpenSource
                | CodeProject
                | OpenAsset
                | RevealAsset
                | CopyAssetPath
                | KeepTransforms(_)
                | Clear
                | Home
                | Focus
                | Wire
                | Grid
                | Live
                | Projection
                | PlaneView
                | Tool(_)
                | Search
        )
    }
}

// Build the menu before entering the native popup loop. Its state is a snapshot,
// so the action handler still checks whether edits are allowed after selection.
impl Studio {
    fn menu_items(&self, kind: Menu, target: Option<&Path>) -> Vec<native_menu::Item> {
        use Action::*;
        use native_menu::Item::*;
        let s = &self.session;
        let item = |label: &str, action: Action| {
            let enabled = (!s.playing || action.available_during_play())
                && match action {
                    Undo => self.doc.undo,
                    Redo => self.doc.redo,
                    Paste => s.copied.is_some(),
                    Backup | RestoreBackup => self.doc.project_explicit,
                    Classic => self.classic.is_some(),
                    Pause | Step => s.playing,
                    _ => true,
                };
            let checked = match action {
                View(game) => s.game == game,
                Bottom(console) => {
                    !self.wide && !s.profiling && s.source.is_none() && s.console == console
                }
                Profiler => !self.wide && s.profiling,
                Expand => self.wide,
                Grid => self.grid,
                Wire => self.wire,
                Live => self.live,
                Snap => s.snap,
                Pause => s.paused,
                _ => false,
            };
            if !enabled {
                Disabled(label.to_owned())
            } else if checked {
                Checked(label.to_owned(), action)
            } else {
                Command(label.to_owned(), action)
            }
        };
        match kind {
            super::Menu::File => vec![
                item("新建场景\tCtrl+N", New),
                item("打开场景或项目…\tCtrl+O", Open),
                item("保存\tCtrl+S", Save),
                item("另存为…\tCtrl+Shift+S", SaveAs),
                Separator,
                item("项目中心…", Hub),
                item("新建项目…", NewProject),
                item("打开项目文件夹…", Project),
                item("打开云霞渡", Demo),
                Separator,
                item("立即备份场景\tCtrl+Alt+S", Backup),
                item("从项目备份恢复…", RestoreBackup),
                item("导入模型…", Import),
                Separator,
                item("构建设置与导出…\tCtrl+Shift+B", Dialog(DialogPage::Build)),
                item("构建并运行…\tCtrl+B", Dialog(DialogPage::Run)),
                Separator,
                item("关闭编辑器窗口\tAlt+F4", CloseWindow),
            ],
            super::Menu::Edit => vec![
                item("撤销\tCtrl+Z", Undo),
                item("重做\tCtrl+Y", Redo),
                Separator,
                item("复制\tCtrl+C", Copy),
                item("粘贴\tCtrl+V", Paste),
                item("创建副本\tCtrl+D", Duplicate),
                item("重命名\tF2", Rename),
                item("删除\tDelete", Delete),
                item("全选可见项\tCtrl+A", SelectAll),
                item("移到根层级", Unparent),
                Separator,
                item("聚焦选中对象\tF", Focus),
                item("对齐主摄像机到视口\tCtrl+Shift+F", Align),
                item("启用吸附", Snap),
                Separator,
                item(
                    if s.playing {
                        "停止\tCtrl+P"
                    } else {
                        "运行\tCtrl+P"
                    },
                    Play,
                ),
                item("暂停\tCtrl+Shift+P", Pause),
                item("单步\tCtrl+Alt+P", Step),
                Separator,
                item("项目设置…", Dialog(DialogPage::Project)),
                item("首选项…", Dialog(DialogPage::Preferences)),
            ],
            super::Menu::Window => vec![
                item("场景", View(false)),
                item("游戏", View(true)),
                item("项目", Bottom(false)),
                item("控制台", Bottom(true)),
                item("帧分析\tF8", Profiler),
                Separator,
                Group(
                    "场景视图",
                    vec![
                        item("显示网格\tG", Grid),
                        item("线框模式", Wire),
                        item("实时渲染", Live),
                        item("重置视角\tHome", Home),
                    ],
                ),
                item("最大化视口\tShift+Space", Expand),
                item("恢复默认布局", ResetLayout),
                Separator,
                item("检查项目脚本\tF6", Diagnose),
                item("完整编辑器", Classic),
            ],
            super::Menu::Help => vec![item("操作指南\tF1", Guide), item("关于淬光 Studio", About)],
            super::Menu::Projects => vec![
                item("新建项目…", NewProject),
                item("打开项目文件夹…", Project),
                item("打开项目文件…", Open),
                Separator,
                item("打开 C# 工程", CodeProject),
            ],
            super::Menu::Assets | super::Menu::AssetContext => asset_menu::items(target),
            super::Menu::Create | super::Menu::Root | super::Menu::Context => {
                object_menu::items(kind)
            }
            super::Menu::Components => Vec::new(), // Uses the searchable component popup.
        }
    }
}

pub fn choose<'a>(entries: impl Iterator<Item = &'a str>, window: &Window) -> Option<usize> {
    native_menu(entries, viewport::native_id(window))
}

fn native_menu<'a>(entries: impl Iterator<Item = &'a str>, owner: HWND) -> Option<usize> {
    // SAFETY: one owned popup, no callback or stored item data. TrackPopupMenu
    // returns the selected command synchronously and all resources are released.
    unsafe {
        let menu = CreatePopupMenu();
        if menu.is_null() {
            return None;
        }
        for (i, title) in entries.enumerate() {
            let text = title.encode_utf16().chain(Some(0)).collect::<Vec<_>>();
            AppendMenuW(menu, MF_STRING, i + 1, text.as_ptr());
        }
        track_menu(menu, owner)
    }
}

// Takes ownership of the popup, including all attached submenus.
pub(super) unsafe fn track_menu(menu: HMENU, owner: HWND) -> Option<usize> {
    unsafe {
        let mut p = windows_sys::Win32::Foundation::POINT::default();
        GetCursorPos(&mut p);
        let id = TrackPopupMenu(
            menu,
            TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON,
            p.x,
            p.y,
            0,
            owner,
            std::ptr::null(),
        );
        DestroyMenu(menu);
        id.checked_sub(1).map(|i| i as usize)
    }
}

impl Studio {
    pub fn drop_reference(&mut self, source: usize, index: usize, field: usize, w: &Window) {
        if self.loading || self.saving || self.session.busy || self.session.playing {
            return;
        }
        let id = self.doc.id;
        let prop = &self.doc.nodes[id].properties[index].fields[field];
        let Some(choices) = self.doc.references.get(&prop.kind) else {
            return;
        };
        let options = choices
            .iter()
            .filter(|s| reference_owner(s) == Some(source))
            .collect::<Vec<_>>();
        let value = match options.as_slice() {
            [] => {
                self.error(format!(
                    "所拖对象不含匹配的 {} 引用。",
                    prop.kind.trim_start_matches("ref:")
                ));
                return;
            }
            [one] => *one,
            _ => {
                let labels = options
                    .iter()
                    .map(|s| s.replace('&', "&&"))
                    .collect::<Vec<_>>();
                let Some(choice) = choose(labels.iter().map(String::as_str), w) else {
                    return;
                };
                options[choice]
            }
        };
        if prop.value.as_str() != Some(value.as_str()) {
            self.request(
                json!({"op":"property","id":id,"index":index,"name":prop.name,"value":value}),
            );
        }
    }
    pub fn set_grid(&mut self, enabled: bool) {
        if self.grid != enabled {
            self.grid = enabled;
            self.viewport.post(json!({"op":"grid","value":enabled}));
        }
    }

    pub fn set_tool(&mut self) {
        self.session.gesture = None;
        self.session.handles.clear();
        let tool = match self.session.tool {
            Tool::Pan => "pan",
            Tool::Move => "move",
            Tool::Scale => "scale",
            Tool::Rotate => "rotate",
        };
        let axis = self.session.axis.map_or(-1, |i| i as i32);
        self.viewport
            .post(json!({"op":"tool","tool":tool,"axis":axis}));
    }
    pub fn apply_asset(&mut self, path: &Path) -> bool {
        let ext = path
            .extension()
            .unwrap_or_default()
            .to_string_lossy()
            .to_lowercase();
        let op = match ext.as_str() {
            "prefab" => "instantiate",
            "cgmat" | "cgmi" => "material",
            "cgfx" => "effect",
            "cs" => "attachScript",
            "obj" | "glb" | "gltf" => "import",
            _ => return false,
        };
        if !self.loading && !self.session.busy && !self.session.playing && !self.saving {
            self.request(json!({"op":op,"path":path,"id":self.doc.id}));
        }
        true
    }

    pub fn selected_file(&self) -> Option<&project::Entry> {
        let assets = &self.session.assets;
        if assets.embedded {
            return None;
        }
        assets.files.get(self.session.selected_asset?)
    }

    pub fn selected_media(&self) -> Option<&project::Entry> {
        self.selected_file().filter(|file| file.media)
    }

    pub fn dismiss_media(&mut self) {
        if self.selected_media().is_some() {
            self.session.selected_asset = None;
            self.viewport.hide_preview();
        }
    }

    pub fn refresh_assets(&mut self) {
        let file = self.selected_file().map(|e| e.path.clone());
        self.session.assets.refresh();
        self.session.selected_asset =
            file.and_then(|p| self.session.assets.files.iter().position(|e| e.path == p));
    }

    pub fn open_selected(&mut self, w: &Window, cx: &mut Context<Self>) {
        let Some(entry) = self.selected_file().cloned() else {
            return;
        };
        if entry.icon == "folder" {
            self.session.selected_asset = None;
            self.session.assets.go(entry.path);
        } else if entry.media {
            self.wide = false;
        } else if project::resource_extension(&entry.path) == Some(".prefab") {
            self.apply_asset(&entry.path);
        } else if entry.openable {
            self.open_asset(&entry.path, w);
        } else {
            cx.reveal_path(&entry.path);
        }
    }

    fn edit_resource(&mut self, path: &Path) {
        let Some(editor) = &self.classic else {
            self.error("未找到资源编辑器，请检查安装目录中的 classic 文件夹。");
            return;
        };
        let project = if self.doc.project_file.is_file() {
            self.doc.project_file.clone()
        } else if !self.doc.project_root.as_os_str().is_empty()
            && let Ok(manifest) = hub::project_file(&self.doc.project_root)
        {
            manifest
        } else {
            self.error("请先打开该资源所属的项目。");
            return;
        };
        match editor.edit_asset(&project, path) {
            Ok(()) if matches!(project::resource_extension(path), Some(".cgmat" | ".cgmi")) => {
                self.log("已启动材质编辑器。保存后，可将材质重新拖到目标对象以更新外观。")
            }
            Ok(()) if project::resource_extension(path) == Some(".cgfx") => {
                self.log("已启动特效编辑器。保存后，可将特效拖到目标对象以更新粒子组件。")
            }
            Ok(()) => self.log(format!("已启动资源编辑器，正在打开 {}", path.display())),
            Err(err) => self.error(format!("无法打开资源，{err}")),
        }
    }

    pub fn open_asset(&mut self, path: &Path, w: &Window) {
        if self.loading || self.session.busy || self.saving {
            return;
        }
        let ext = path
            .extension()
            .unwrap_or_default()
            .to_string_lossy()
            .to_lowercase();
        if ext == "cs" {
            self.open_script(path, 1);
        } else if self.session.playing {
            self.error("请先停止运行。");
        } else if matches!(ext.as_str(), "cgs" | "cgproject" | "unity" | "prefab") {
            if !self.doc.dirty() || confirm_discard(w) {
                self.stop_flight();
                self.loading = true;
                self.opening = Self::scene_label(path);
                self.status = "正在加载…".into();
                self.viewport.post(json!({"op":"load","path":path}));
            }
        } else if project::resource_extension(path).is_some() {
            self.edit_resource(path);
        } else if matches!(ext.as_str(), "obj" | "glb" | "gltf") {
            self.apply_asset(path);
        } else {
            self.error("无法打开此类型的文件。");
        }
    }

    fn prompt_open(&mut self, folder: bool, import: bool, window: &Window, cx: &mut Context<Self>) {
        let task = cx.prompt_for_paths(gpui::PathPromptOptions {
            files: !folder,
            directories: folder,
            multiple: false,
            prompt: Some(
                if folder {
                    "选择项目目录"
                } else if import {
                    "导入模型"
                } else {
                    "打开场景或项目"
                }
                .into(),
            ),
        });
        cx.spawn_in(window, async move |this, cx| {
            if let Ok(Ok(Some(paths))) = task.await
                && let Some(path) = paths.first()
            {
                let _ = this.update_in(cx, |s, w, cx| {
                    let file = if folder {
                        super::hub::project_file(path)
                    } else {
                        Ok(path.clone())
                    };
                    match file {
                        Ok(p) => s.open_asset(&p, w),
                        Err(e) => s.error(e),
                    }
                    cx.notify();
                });
            }
        })
        .detach();
    }

    pub fn launch_classic(&mut self) {
        if let Some(editor) = &self.classic {
            let project = self
                .doc
                .project_explicit
                .then_some(self.doc.project_file.as_path());
            match editor.open(&self.doc.path, project) {
                Ok(_) => self.log("已打开完整编辑器。两边的后续修改相互独立。"),
                Err(e) => self.error(format!("启动失败   {e}")),
            }
        } else {
            self.error("没有找到完整编辑器。");
        }
    }

    pub fn prompt_save(&mut self, launch: bool, close: bool, cx: &mut Context<Self>) {
        let folder = self
            .doc
            .path
            .parent()
            .map(PathBuf::from)
            .or_else(|| {
                if self.doc.project_root.as_os_str().is_empty() {
                    return None;
                }
                let assets = self.doc.project_root.join("Assets");
                let scenes = assets.join("Scenes");
                Some(if scenes.is_dir() { scenes } else { assets })
            })
            .unwrap_or_else(|| std::env::current_dir().unwrap_or_default());
        let filename = if self.doc.path.as_os_str().is_empty() {
            format!("{}.cgs", self.doc.name)
        } else {
            format!("{} - 副本.cgs", self.doc.name)
        };
        let task = cx.prompt_for_new_path(&folder, Some(&filename));
        cx.spawn(async move |this, cx| {
            if let Ok(Ok(Some(mut path))) = task.await {
                let _ = this.update(cx, |s, cx| {
                    path.set_extension("cgs");
                    if path.exists() {
                        s.error("文件已存在，请使用新的文件名。");
                    } else {
                        s.open_after_save = launch;
                        s.close_after_save = close;
                        s.save_copy(path, false);
                    }
                    cx.notify();
                });
            }
        })
        .detach();
    }

    pub fn display_bottom(&mut self, console: bool) {
        if self.session.profiling {
            self.session.profiling = false;
            self.viewport.post(json!({"op":"profile","value":false}));
        }
        self.session.source = None;
        self.session.console = console;
    }

    pub fn show_source(&mut self, path: PathBuf, line: usize) {
        let Ok(text) = std::fs::read_to_string(&path) else {
            self.error("无法读取源码，文件可能已经移动。");
            return;
        };
        let lines = text
            .lines()
            .map(|line| line.replace('\t', "    "))
            .collect::<Vec<_>>();
        let scroll = UniformListScrollHandle::new();
        let line = line.clamp(1, lines.len().max(1));
        scroll.scroll_to_item(line - 1, ScrollStrategy::Center);
        self.session.source = Some(Source {
            path,
            line,
            lines,
            scroll,
        });
    }
    pub fn act(&mut self, action: Action, w: &mut Window, cx: &mut Context<Self>) {
        use Action::*;
        if self.loading || self.session.busy || self.saving {
            return;
        }
        self.stop_flight();
        self.finish_scrub();
        if self.entry.as_ref().is_some_and(|(_, s)| !s.is_empty()) {
            self.error("请按 Enter 确认数值，或按 Esc 取消输入。");
            cx.notify();
            return;
        }
        self.entry = None;
        if matches!(action, Menu(super::Menu::Components)) {
            if self.session.playing {
                self.log("停止运行后可添加组件。");
            } else if !self.doc.nodes.is_empty() {
                self.open_component_picker();
            }
            cx.notify();
            return;
        }
        if let Menu(kind) = action {
            let target = if matches!(kind, super::Menu::AssetContext) {
                self.selected_file().map(|entry| entry.path.clone())
            } else {
                None
            };
            let items = self.menu_items(kind, target.as_deref());
            // TrackPopupMenu runs a nested Windows message loop. Release the
            // editor and window borrows before it can dispatch another close.
            cx.spawn_in(w, async move |this, cx| {
                let Ok(owner) = this.update_in(cx, |_, w, _| viewport::native_id(w)) else {
                    return;
                };
                if let Some(chosen) = native_menu::choose(owner, &items) {
                    let _ = this.update_in(cx, |s, w, cx| {
                        if let Some(path) = target.as_ref()
                            && s.selected_file().map(|e| &e.path) != Some(path)
                        {
                            return;
                        }
                        s.act(chosen, w, cx);
                        cx.notify();
                    });
                }
            })
            .detach();
            return;
        }
        if self.session.playing && !action.available_during_play() {
            self.error("停止运行后可编辑场景。");
            cx.notify();
            return;
        }
        self.session.text = None;
        let id = self.doc.id;
        match action {
            CloseWindow => {
                // Route through the ordinary window close handler, including its save prompt.
                unsafe { PostMessageW(viewport::native_id(w), WM_CLOSE, 0, 0) };
            }
            Guide | About => {
                let text = if matches!(action, Guide) {
                    "场景编辑    Q / W / E / R 切换工具，F 聚焦，G 显示网格\n\
                     右键转向，WASD 移动，Q / E 升降，Shift 加速\n\
                     Ctrl+Shift+A 添加组件，Ctrl+S 保存，Ctrl+Alt+S 备份\n\n\
                     Ctrl+P 运行或停止，Ctrl+Shift+P 暂停，Ctrl+Alt+P 单步\n\
                     F6 检查脚本，F8 查看帧分析\n\n\
                     Ctrl+Shift+B 打开构建设置，Ctrl+B 打开构建并运行\n\
                     在「编辑」中打开项目设置和首选项，按 Ctrl+F 搜索。".to_owned()
                } else {
                    format!("淬光 Studio    CuiGuang Engine 1.0 Preview\n\nWindows x64    ·    Direct3D 11\n{}", self.doc.device)
                };
                let body = text.encode_utf16().chain(Some(0)).collect::<Vec<_>>();
                // SAFETY: both UTF-16 strings are terminated and live through this modal call.
                unsafe { MessageBoxW(viewport::native_id(w), body.as_ptr(), windows_sys::w!("淬光 Studio"), MB_OK | MB_ICONINFORMATION) };
            }
            ResetLayout => {
                self.wide = false;
                self.display_bottom(false);
                (self.session.left, self.session.right, self.session.bottom) = Session::DEFAULT_LAYOUT;
            }
            New | Demo if !self.doc.dirty() || confirm_discard(w) => {
                self.loading = true;
                self.opening = if matches!(action, New) { "新场景" } else { "云霞渡" }.into();
                self.viewport.post(if matches!(action, New) {
                    json!({"op":"new"})
                } else {
                    json!({"op":"load","path":""})
                });
            }
            NewProject | Hub => super::hub::open(cx,matches!(action,NewProject)),
            Open | Project | Import => {
                self.prompt_open(matches!(action, Project), matches!(action, Import), w, cx)
            }
            _ if self.doc.nodes.is_empty() => return,
            Save if !self.doc.path.as_os_str().is_empty() => {
                self.save_copy(self.doc.path.clone(), true);
            }
            Save | SaveAs => self.prompt_save(false, false, cx),
            Backup | RestoreBackup if !self.doc.project_explicit => {
                self.error("请先打开 .cgproject 项目。")
            }
            Backup => self.viewport.post(json!({"op":"backup"})),
            RestoreBackup => self.restore_backup(w),
            Dialog(page) => {
                let owner = viewport::native_id(w) as isize;
                self.request(json!({"op":"dialog", "page":page, "owner":owner}));
            }
            Classic => {
                if !self.doc.dirty()
                    && (!self.doc.path.as_os_str().is_empty() || !self.doc.project_explicit)
                {
                    self.launch_classic();
                } else if confirm(w, "要先保存当前场景，再在完整编辑器中打开吗？")
                {
                    if self.doc.path.as_os_str().is_empty() {
                        self.prompt_save(true, false, cx);
                    } else {
                        self.open_after_save = true;
                        self.save_copy(self.doc.path.clone(), true);
                    }
                }
            }
            Home => {
                if let Some((_, grid)) = self.session.before_2d.take() {
                    self.set_grid(grid);
                }
                self.session.ortho = self.doc.ortho;
                self.viewport.post(json!({"op":"home"}));
            }
            Focus => self.viewport.post(json!({"op":"focus"})),
            Align => self.request(json!({"op":"alignCamera"})),
            Enabled if !self.doc.group.is_empty()=>self.request(json!({"op":"enabled","ids":self.doc.ids(),"value":!self.doc.nodes[id].state.enabled})),
            Reset if !self.doc.group.is_empty()=>self.request(json!({"op":"reset","ids":self.doc.ids()})),
            Enabled => self.change(|state| state.enabled = !state.enabled),
            Reset => self.change(|state| state.values = [0., 0., 0., 0., 0., 0., 1., 1., 1.]),
            Undo if self.doc.undo => self.request(json!({"op":"undo"})),
            Redo if self.doc.redo => self.request(json!({"op":"redo"})),
            Expand => {
                self.dismiss_media();
                self.wide = !self.wide;
            }
            Tool(mode) => {
                self.session.tool = mode;
                self.set_tool();
            }
            Axis(axis) => {
                self.session.axis = if self.session.axis == Some(axis) {
                    None
                } else {
                    Some(axis)
                };
                self.set_tool();
            }
            Snap => self.session.snap = !self.session.snap,
            PlaneView => {
                if let Some((projection, grid)) = self.session.before_2d.take() {
                    self.session.ortho = projection;
                    self.set_grid(grid);
                } else {
                    self.session.before_2d = Some((self.session.ortho, self.grid));
                    self.session.ortho = true;
                    self.set_grid(true);
                }
                self.viewport.post(json!({"op":"planeView","value":self.session.before_2d.is_some()}));
            }
            Grid => self.set_grid(!self.grid),
            Wire | Live | Projection => {
                let (op, field) = match action {
                    Wire => ("wire", &mut self.wire),
                    Projection => ("projection", &mut self.session.ortho),
                    _ => ("live", &mut self.live),
                };
                *field = !*field;
                self.viewport
                    .post(json!({"op":op,"value":*field,"ortho":*field}));
            }
            CreateChild(shape) => self.request(json!({"op":"create","shape":shape,"parent":id})),
            Create(shape) => self.request(json!({"op":"create","shape":shape})),
            CreateAsset(NewAsset::Config)=>self.request(json!({"op":"assetMenu"})),
            CreateAsset(kind) => self.begin_asset(kind),
            OpenAsset => self.open_selected(w, cx),
            ApplyAsset => {
                if let Some(entry) = self.selected_file().cloned() {
                    self.apply_asset(&entry.path);
                }
            }
            MaterialInstance => {
                if let Some(entry) = self.selected_file()
                    && project::resource_extension(&entry.path) == Some(".cgmat") {
                    self.session.assets.parent_material = Some(entry.path.clone());
                    self.begin_asset(NewAsset::Resource(".cgmi"));
                }
            }
            CopyAssetPath => {
                if let Some(entry) = self.selected_file() {
                    cx.write_to_clipboard(gpui::ClipboardItem::new_string(entry.path.display().to_string()));
                }
            }
            RevealAsset => {
                let a = &self.session.assets;
                let item = self.session.selected_asset.and_then(|n| a.files.get(n));
                cx.reveal_path(item.map_or(&a.folder, |entry| &entry.path));
            }
            Delete => self.request(json!({"op":"delete","id":id,"ids":self.doc.ids()})),
            Duplicate => self.request(json!({"op":"duplicate","id":id,"ids":self.doc.ids()})),
            SelectAll=>{
                let ids=self.doc.rows().iter().map(|r|r.0).collect::<std::collections::HashSet<_>>();
                if let Some(&first)=ids.iter().min() {
                    if !ids.contains(&id){self.select(first);}
                    if ids.len()>1{self.doc.group=ids;self.sync_selection();}
                }
            }
            ApplyPrefab=>{
                if let Some(path)=&self.doc.nodes[id].prefab && confirm(w,&format!("将当前子树写入预制体？\n{}\n\n此操作会覆盖磁盘资源，不能通过场景撤销恢复。", path.display())){
                    self.request(json!({"op":"applyPrefab","id":id,"confirmed":true}));
                }
            }
            RevertPrefab=>self.request(json!({"op":"revertPrefab","id":id})),
            KeepTransforms(position) if self.session.playing=>{
                self.request(json!({"op":"keepTransforms","ids":self.doc.ids(),"positionOnly":position}));
            }
            Copy => {
                self.session.copied = Some(self.doc.ids());
                self.log(format!("已复制 {} 个对象",self.doc.group.len().max(1)));
            }
            Paste => {
                if let Some(source) = &self.session.copied {
                    self.request(json!({"op":"duplicate","id":source[0],"ids":source}));
                }
            }
            Unparent => self.request(json!({"op":"reparent","id":id,"ids":self.doc.ids(),"parent":-1})),
            Rename => {
                self.wide = false;
                self.doc.select(id);
                self.sync_selection();
                self.reveal();
                self.begin_text(Field::RenameInTree, self.doc.nodes[id].name.clone());
            }
            InspectorRename => self.begin_text(Field::Rename, self.doc.nodes[id].name.clone()),
            Search => self.begin_text(Field::Search, self.doc.filter.clone()),
            Remove(index) => self.request(json!({"op":"removeComponent","id":id,"index":index})),
            Play if !self.session.playing => {
                if self.doc.project_explicit {
                    self.status = "正在编译脚本并启动游戏…".into();
                    self.failed = false;
                }
                self.start_play();
            }
            Play | Stop if self.session.playing => self.request(json!({"op":"stop"})),
            Pause if self.session.playing => self.request(json!({"op":"pause"})),
            Step if self.session.playing => self.request(json!({"op":"step"})),
            Reload if self.session.playing => {
                self.session.restart = true;
                self.request(json!({"op":"stop"}));
            }
            View(game) => self.request(json!({"op":"view","game":game})),
            Bottom(console) => {
                self.wide = false;
                self.display_bottom(console);
            }
            Diagnose=>{
                self.wide=false;
                self.display_bottom(true);
                self.session.logs.retain(|l|l.location.is_none());
                self.log("正在检查 Assets 下的 C# 脚本…");
                self.request(json!({"op":"diagnose"}));
            }
            Profiler=>{
                self.wide=false;
                if self.session.profiling{self.display_bottom(self.session.console);}
                else{
                    self.session.profiling=true;
                    self.session.profile=None;
                    self.viewport.post(json!({"op":"profile","value":true}));
                }
            }
            CodeProject=>self.request(json!({"op":"openCodeProject"})),
            RevealSource | OpenSource=>{
                if let Some(source)=&self.session.source{
                    if matches!(action,OpenSource){
                        self.open_script(&source.path.clone(),source.line);
                    }else{cx.reveal_path(&source.path);}
                }
            }
            Refresh => {
                self.refresh_assets();
                if self.doc.project_explicit {
                    self.viewport.post(json!({"op":"refreshTables"}));
                }
            }
            Clear => self.session.logs.clear(),
            _ => {}
        }
        cx.notify();
    }

    pub fn key(&mut self, event: &KeyDownEvent, window: &mut Window, cx: &mut Context<Self>) {
        let stroke = &event.keystroke;
        let k = stroke.key.as_str();
        let m = stroke.modifiers;
        if self.session.slider.is_some() {
            if k == "escape" {
                self.session.slider = None;
                cx.notify();
            }
            return;
        }
        if self.session.text.is_some() {
            self.text_key(stroke, window, cx);
            return;
        }
        if k == "escape" && self.selected_media().is_some() {
            self.dismiss_media();
            cx.notify();
            return;
        }
        if self.session.anchor_picker && k == "escape" {
            self.session.anchor_picker = false;
            cx.notify();
            return;
        }
        if let Some((axis, mut value)) = self.entry.take() {
            match k {
                "escape" => {}
                "enter" if value.is_empty() => {}
                "enter" => {
                    if let Ok(n) = value.parse::<f32>()
                        && n.is_finite()
                    {
                        self.change(|state| state.values[axis] = n);
                    } else {
                        self.entry = Some((axis, value));
                    }
                }
                _ => {
                    if k == "backspace" {
                        value.pop();
                    } else if k.len() == 1 && "0123456789.-".contains(k) && value.len() < 14 {
                        value.push_str(k);
                    }
                    self.entry = Some((axis, value));
                }
            }
            cx.notify();
            return;
        }
        if !m.control
            && self.session.playing
            && self.session.game
            && !matches!(k, "escape" | "f1" | "f8")
        {
            if let Some(key) = game_key(k)
                && self.session.held.insert(key.clone())
            {
                self.viewport
                    .post(json!({"op":"key","key":key,"down":true}));
            }
            return;
        }
        if !m.control && self.looking() {
            if k == "escape" {
                self.stop_flight();
            } else if flight::Flight::is_direction(k) {
                self.flight_input(k, true, m.shift);
            }
            return;
        }
        // Repeats still arrive if the right button was released first.
        // Don't let one of them switch the transform tool or toggle play.
        if event.is_held && (flight::Flight::is_direction(k) || (m.control && k == "p")) {
            return;
        }
        let action = match (m.control, k) {
            (true, "s") if m.alt => Action::Backup,
            (true, "s") if m.shift => Action::SaveAs,
            (true, "s") => Action::Save,
            (true, "b") if !m.alt && !event.is_held => Action::Dialog(if m.shift {
                DialogPage::Build
            } else {
                DialogPage::Run
            }),
            (true, "a") if m.shift => Action::Menu(Menu::Components),
            (true, "a") => Action::SelectAll,
            (false, "f1") if !event.is_held => Action::Guide,
            (false, "f6") => Action::Diagnose,
            (false, "f8") => Action::Profiler,
            (true, "o") => Action::Open,
            (true, "n") if m.shift => Action::Create("empty"),
            (true, "n") if m.alt => Action::CreateChild("empty"),
            (true, "n") => Action::New,
            (true, "p") if m.shift => Action::Pause,
            (true, "p") if m.alt => Action::Step,
            (true, "p") => Action::Play,
            (true, "d") => Action::Duplicate,
            (true, "c") => Action::Copy,
            (true, "v") => Action::Paste,
            (true, "z") if m.shift => Action::Redo,
            (true, "z") => Action::Undo,
            (true, "y") => Action::Redo,
            (true, "f") if m.shift => Action::Align,
            (true, "f") => Action::Search,
            (true, "r") => Action::Refresh,
            (false, "escape") if self.session.playing => Action::Stop,
            (false, "escape") if self.wide => Action::Expand,
            (false, "delete") => Action::Delete,
            (false, "f2") => Action::Rename,
            (false, "q") => Action::Tool(Tool::Pan),
            (false, "w") => Action::Tool(Tool::Move),
            (false, "e") => Action::Tool(Tool::Rotate),
            (false, "r") => Action::Tool(Tool::Scale),
            (false, "x") => Action::Axis(0),
            (false, "y") => Action::Axis(1),
            (false, "z") => Action::Axis(2),
            (false, "f") => Action::Focus,
            (false, "g") => Action::Grid,
            (false, "home") => Action::Home,
            (false, "space") => Action::Expand,
            (false, "left" | "right")
                if self.doc.filter.is_empty() && !self.doc.nodes.is_empty() =>
            {
                let id = self.doc.id;
                let right = k == "right";
                if let Some(i) = self.doc.rows().iter().position(|r| r.0 == id) {
                    let has_children = self.doc.rows()[i].2;
                    if has_children && self.doc.is_collapsed(id) == right {
                        self.doc.toggle_branch(id);
                    } else if right && has_children {
                        let child = self.doc.rows()[i + 1].0;
                        self.select(child);
                    } else if !right && self.doc.nodes[id].parent >= 0 {
                        self.select(self.doc.nodes[id].parent as usize);
                    }
                    self.reveal();
                    cx.notify();
                }
                return;
            }
            (false, "up" | "down") if !self.doc.nodes.is_empty() => {
                let rows = self.doc.rows();
                if let Some(i) = rows.iter().position(|r| r.0 == self.doc.id) {
                    let next = if k == "down" {
                        (i + 1).min(rows.len() - 1)
                    } else {
                        i.saturating_sub(1)
                    };
                    self.choose_nodes(rows[next].0, false, m.shift);
                    self.reveal();
                    cx.notify();
                }
                return;
            }
            _ => return,
        };
        self.act(action, window, cx);
    }

    pub fn key_up(&mut self, event: &KeyUpEvent, _: &mut Window, _: &mut Context<Self>) {
        self.flight_input(&event.keystroke.key, false, event.keystroke.modifiers.shift);
        if let Some(key) = game_key(&event.keystroke.key)
            && self.session.held.remove(&key)
        {
            self.viewport
                .post(json!({"op":"key","key":key,"down":false}));
        }
    }

    pub fn release_keys(&mut self) {
        self.stop_flight();
        self.drag = None;
        self.session.orbit = false;
        self.session.gesture = None;
        for key in self.session.held.drain() {
            self.viewport
                .post(json!({"op":"key","key":key,"down":false}));
        }
    }

    pub fn pointer_down(&mut self, event: &MouseDownEvent, w: &mut Window, cx: &mut Context<Self>) {
        if self.loading
            || !self.has_frame
            || self.session.busy
            || self.benchmark.is_some()
            || self.saving
            || self.doc.nodes.is_empty()
        {
            return;
        }
        self.session.text = None;
        self.entry = None;
        if self.session.game {
            if self.session.playing && !self.session.paused && event.button == MouseButton::Left {
                let bounds = self.viewport.bounds.get();
                let p = event.position - bounds.origin;
                self.session.held.insert("Mouse0".into());
                self.viewport
                    .post(json!({"op":"key","key":"Mouse0","down":true}));
                self.viewport.post(
                    json!({"op":"click","x":p.x/bounds.size.width,"y":p.y/bounds.size.height}),
                );
            }
            cx.notify();
            return;
        }
        if self.looking() {
            return;
        }
        if event.button != MouseButton::Left
            || event.modifiers.alt
            || self.session.tool == Tool::Pan
        {
            self.drag = Some((event.button, event.position));
            self.session.context_click = (event.button == MouseButton::Right
                && !self.session.playing
                && !event.modifiers.alt)
                .then_some(event.position);
            self.session.orbit = event.modifiers.alt
                && event.button == MouseButton::Left
                && self.session.before_2d.is_none();
        } else if !self.session.playing {
            let p = event.position - self.viewport.bounds.get().origin;
            let dpi = w.scale_factor();
            let (x, y) = (f32::from(p.x) * dpi, f32::from(p.y) * dpi);
            let hit = handles::pick(
                &self.session.handles,
                self.session.tool,
                self.session.axis,
                x,
                y,
            );
            self.session.gesture = Some(Gesture {
                handle: hit,
                ui: self
                    .session
                    .ui_rect
                    .filter(|_| self.session.tool == Tool::Move && self.doc.group.is_empty())
                    .and_then(|rect| rect.hit(self.doc.id, x, y, dpi, hit)),
                start: event.position,
                before: self.doc.nodes[self.doc.id].state,
                changed: false,
            });
        }
        cx.notify();
    }

    pub fn pointer_up(&mut self, e: &gpui::MouseUpEvent, _: &mut Window, cx: &mut Context<Self>) {
        if self.benchmark.is_some() {
            return;
        }
        if e.button == MouseButton::Right {
            let bounds = self.viewport.bounds.get();
            let clicked = self.looking()
                && !self.session.game
                && !self.session.playing
                && bounds.contains(&e.position)
                && self
                    .session
                    .context_click
                    .is_some_and(|start| click_distance(start, e.position) < 4.);
            self.stop_flight();
            if clicked {
                let p = e.position - bounds.origin;
                self.request(json!({"op":"contextPick","x":p.x/bounds.size.width,"y":p.y/bounds.size.height}));
            }
        }
        if self.drag.is_some_and(|(button, _)| button == e.button) {
            self.drag = None;
            self.session.orbit = false;
        }
        if e.button == MouseButton::Left {
            if self.session.held.remove("Mouse0") {
                self.viewport
                    .post(json!({"op":"key","key":"Mouse0","down":false}));
            }
            self.finish_slider(e.position.x);
            self.finish_scrub();
            self.session.hierarchy_drag = None;
            self.session.resize = None;
            if let Some(drag) = self.session.gesture.take()
                && !drag.changed
                && f32::from(e.position.x - drag.start.x).abs()
                    + f32::from(e.position.y - drag.start.y).abs()
                    < 4.
            {
                let b = self.viewport.bounds.get();
                let p = e.position - b.origin;
                self.viewport
                    .post(json!({"op":"pick","x":p.x/b.size.width,"y":p.y/b.size.height}));
            }
        }
        cx.notify();
    }

    pub fn motion(&mut self, event: &MouseMoveEvent, w: &mut Window, cx: &mut Context<Self>) {
        if self.benchmark.is_some() {
            return;
        }
        if self.session.game && self.session.playing && !self.session.paused {
            let bounds = self.viewport.bounds.get();
            if bounds.size.width > px(0.) && bounds.size.height > px(0.) {
                let p = event.position - bounds.origin;
                self.viewport.post(
                    json!({"op":"pointer","x":p.x/bounds.size.width,"y":p.y/bounds.size.height}),
                );
            }
        }
        if let Some(slider) = self.session.slider.as_mut() {
            if event.pressed_button == Some(MouseButton::Left) {
                slider.pointer = event.position.x;
            } else {
                self.session.slider = None;
            }
            cx.notify();
            return;
        }
        if let Some((panel, start, original)) = self.session.resize {
            if !event.dragging() {
                self.session.resize = None;
                return;
            }
            let size = w.viewport_size();
            let x = f32::from(event.position.x) - start;
            let y = f32::from(event.position.y) - start;
            match panel {
                0 => {
                    self.session.left = (original + x).clamp(
                        180.,
                        (f32::from(size.width) - self.session.right - 480.).max(180.),
                    )
                }
                1 => {
                    self.session.right = (original - x).clamp(
                        276.,
                        (f32::from(size.width) - self.session.left - 480.).max(276.),
                    )
                }
                _ => {
                    self.session.bottom =
                        (original - y).clamp(108., (f32::from(size.height) - 350.).max(108.))
                }
            }
            cx.notify();
            return;
        }
        self.apply_motion(event, cx);
    }

    pub fn apply_motion(&mut self, event: &MouseMoveEvent, cx: &mut Context<Self>) {
        if self.looking() && event.pressed_button.is_none() {
            self.stop_flight();
            return;
        }
        let steps = self
            .preferences
            .steps(self.session.snap || event.modifiers.control);
        if let Some(scrub) = self.scrub.as_mut() {
            if !event.dragging() {
                self.finish_scrub();
                return;
            }
            let dx = f32::from(event.position.x) - scrub.start;
            if !scrub.changed && dx.abs() < 2. {
                return;
            }
            let record = !scrub.changed;
            scrub.changed = true;
            let a = scrub.axis;
            let value = scrub.before.values[a] + dx * [0.025, 0.5, 0.01][a / 3];
            self.doc.nodes[self.doc.id].state.values[a] = snap(value, steps[a / 3]);
            self.sync(record);
            cx.notify();
        } else if let Some(g) = self.session.gesture.as_mut() {
            if !event.dragging() {
                self.session.gesture = None;
                return;
            }
            let delta = event.position - g.start;
            let (dx, dy) = (f32::from(delta.x), -f32::from(delta.y));
            if !g.changed && dx.abs() + dy.abs() < 4. {
                return;
            }
            if let Some(drag) = g.ui {
                if drag.id != self.doc.id
                    || self.saving
                    || self.session.busy
                    || self.session.playing
                {
                    self.session.gesture = None;
                    return;
                }
                let Some([x, y, z]) = drag.position(dx, -dy, steps[0]) else {
                    return;
                };
                let record = !g.changed;
                g.changed = true;
                self.doc.dirty = true;
                if !drag.anchored {
                    self.doc.nodes[drag.id].state.values[..3].copy_from_slice(&[x, y, z]);
                    self.sync(record);
                    cx.notify();
                    return;
                }
                self.doc.nodes[drag.id].state.values[2] = z;
                if let Some(rect) = self.doc.nodes[drag.id]
                    .properties
                    .iter_mut()
                    .find(|info| info.name == "RectTransformComponent")
                {
                    for field in &mut rect.fields {
                        let value = match field.name.as_str() {
                            "AnchoredPosition.X" => x,
                            "AnchoredPosition.Y" => y,
                            _ => continue,
                        };
                        field.value = json!(value.to_string());
                    }
                }
                self.viewport
                    .post(json!({"op":"uiMove","id":drag.id,"x":x,"y":y,"z":z,"record":record}));
                cx.notify();
                return;
            }
            let Some((axis, dx, dy)) = g.handle.project(self.session.tool, dx, -dy) else {
                return;
            };
            let values = drag_values(g.before.values, self.session.tool, axis, dx, dy, steps);
            if values != self.doc.nodes[self.doc.id].state.values {
                let record = !g.changed;
                g.changed = true;
                self.doc.nodes[self.doc.id].state.values = values;
                self.sync(record);
                cx.notify();
            }
        } else if let Some((button, previous)) = self.drag {
            if event.pressed_button != Some(button) {
                if !self.looking() {
                    self.drag = None;
                    self.session.orbit = false;
                }
                return;
            }
            if event.position == previous {
                return;
            }
            if let Some(start) = self.session.context_click {
                if click_distance(start, event.position) < 4. {
                    return;
                }
                // Returning to the starting point after a drag must not open a menu.
                self.session.context_click = None;
            }
            let (mode, (sx, sy)) = if self.session.orbit {
                ("orbit", (0.004, 0.004))
            } else if button == MouseButton::Right && self.session.before_2d.is_none() {
                ("look", self.preferences.look_scale())
            } else {
                ("pan", (0.01, 0.01))
            };
            self.viewport.post(json!({"op":mode,"x":f32::from(event.position.x-previous.x)*sx,"y":f32::from(event.position.y-previous.y)*sy}));
            self.drag = Some((button, event.position));
        }
    }
}

fn click_distance(start: Point<Pixels>, end: Point<Pixels>) -> f32 {
    f32::from(end.x - start.x).abs() + f32::from(end.y - start.y).abs()
}

// ReferenceChoices uses "name   #owner.component", with one-based indices.
fn reference_owner(label: &str) -> Option<usize> {
    let suffix = label.rsplit_once("   #")?.1;
    suffix
        .split('.')
        .next()?
        .parse::<usize>()
        .ok()?
        .checked_sub(1)
}
fn game_key(key: &str) -> Option<String> {
    let normalized = match key {
        "space" => "Space",
        "left" => "Left",
        "right" => "Right",
        "up" => "Up",
        "down" => "Down",
        "enter" => "Return",
        "tab" => "Tab",
        "backspace" => "Back",
        "shift" => "LeftShift",
        _ if key.len() == 1 && key.as_bytes()[0].is_ascii_alphabetic() => {
            return Some(key.to_uppercase());
        }
        _ if key.len() == 1 && key.as_bytes()[0].is_ascii_digit() => {
            return Some(format!("D{key}"));
        }
        _ => return None,
    };
    Some(normalized.into())
}

fn snap(value: f32, step: f32) -> f32 {
    if step > 0. {
        (value / step).round() * step
    } else {
        value
    }
}

fn drag_values(
    mut values: [f32; 9],
    mode: Tool,
    axis: Option<usize>,
    x: f32,
    y: f32,
    steps: [f32; 3],
) -> [f32; 9] {
    let (row, delta) = match mode {
        Tool::Pan => return values,
        Tool::Move => (0, [x * 0.02, y * 0.02, x * 0.02]),
        Tool::Rotate => (1, [y * 0.5, x * 0.5, x * 0.5]),
        Tool::Scale => (2, [(x + y) * 0.01; 3]),
    };
    for i in 0..3 {
        if let Some(lock) = axis {
            if i != lock {
                continue;
            }
        } else if row != 2 && i == 2 {
            continue;
        }
        let index = 3 * row + i;
        let value = snap(values[index] + delta[i], steps[row]);
        values[index] = if row == 2 && value.abs() < 0.001 {
            0.001
        } else {
            value
        };
    }
    values
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn dialog_pages_match_bridge_and_require_edit_mode() {
        for (page, key) in [
            (DialogPage::Build, "build"),
            (DialogPage::Run, "run"),
            (DialogPage::Project, "project"),
            (DialogPage::Preferences, "preferences"),
        ] {
            assert_eq!(json!(page), key);
            assert!(!Action::Dialog(page).available_during_play());
        }
    }

    #[test]
    fn drag_reference_matches_owner_and_ignores_suffixes_inside_names() {
        assert_eq!(reference_owner("无"), None);
        assert_eq!(reference_owner("灯光   #10"), Some(9));
        assert_eq!(reference_owner("灯光   #10   #5.3"), Some(4));
        assert_eq!(reference_owner("墙壁   #0.1"), None);
    }
    #[test]
    fn constrained_drag_respects_snap_and_untouched_axes() {
        let initial = [1., 2., 3., 0., 0., 0., 1., 1., 1.];
        let steps = Preferences::default().steps(true);
        assert_eq!(
            drag_values(initial, Tool::Move, Some(2), 34., 22., steps)[..3],
            [1., 2., 3.5]
        );
        assert_eq!(
            drag_values(initial, Tool::Rotate, None, 38., -60., steps)[3..6],
            [-30., 15., 0.]
        );
        assert_eq!(
            drag_values(initial, Tool::Scale, None, 45., 5., steps)[6..],
            [1.5, 1.5, 1.5]
        );
        assert_eq!(
            drag_values(initial, Tool::Pan, None, 1., 1., [0.; 3]),
            initial
        );
        assert_eq!(
            drag_values(initial, Tool::Move, Some(2), 34., 22., [0.25, 30., 0.5])[..3],
            [1., 2., 3.75]
        );
        assert_eq!(snap(0.3125, 0.), 0.3125);
    }
}
