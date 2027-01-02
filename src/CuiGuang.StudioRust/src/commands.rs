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
    pub vertex: bool,
    pub start: Point<Pixels>,
    pub dpi: f32,
    pub changed: bool,
    pub handle: handles::Hit,
    pub ui: Option<handles::UiDrag>,
}

#[derive(Clone, Copy)]
pub enum Menu {
    Modes,
    File,
    Edit,
    Create,
    Root,
    Components,
    Assets,
    AssetContext,
    Projects,
    Window,
    Layout,
    Device,
    Zoom,
    CameraSpeed,
    ViewOptions,
    ViewCamera,
    ViewShading,
    ViewShow,
    ViewComposition,
    SnapSteps,
    ProjectOptions,
    AssetTypes,
    Help,
    Context,
    Layers,
}
#[derive(Clone, Copy, serde::Serialize)]
#[serde(rename_all = "lowercase")]
pub enum DialogPage {
    Build,
    Run,
    Project,
    Layers,
    Preferences,
}

#[derive(Clone, Copy)]
pub enum Action {
    EditView(views::Command),
    ViewTool(view_tools::Command),
    SetSnapSteps(Option<[f32; 3]>),
    Workspace(&'static str),
    World(world::Mode),
    Tiles(tiles::Tool),
    Palette,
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
    SaveLayout,
    Preset(usize),
    SavePreset(usize),
    Desk(team::Panel),
    Device(usize),
    Zoom(usize),
    SafeArea,
    SplitPanels(bool),
    FullDrawer,
    DockTools,
    CameraSpeed(usize),
    Guide,
    About,
    Backup,
    RestoreBackup,
    Classic,
    ModelStudio,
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
    SetLayer(u8),
    Reset,
    Expand,
    Snap,
    Pivot,
    LocalAxes,
    Hide,
    ShowAll,
    Isolate,
    Place(&'static str),
    Tool(Tool),
    Axis(usize),
    Create(&'static str),
    CreateChild(&'static str),
    CreateAsset(NewAsset),
    OpenAsset,
    ApplyAsset,
    MaterialInstance,
    CopyAssetPath,
    OrganizeAsset(project::AssetOp),
    ReferenceGraph,
    SyncLinked,
    AutoSync,
    ProjectColumns(bool),
    ProjectFilter(&'static str),
    ProjectList(bool),
    CollapseFolders,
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
    ToggleDrawer(bool),
    AnimationController,
    SkySettings,
    SceneDirector,
    SurfaceTools(&'static str),
    Diagnose,
    Profiler,
    ScenePerformance,
    ApplyPrefab,
    KeepTransforms(bool),
    RefreshPrefab,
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
    RestartBridge,
    RecoverLatest,
    DismissRecovery,
}

pub(crate) fn confirm(window: &Window, text: &str) -> bool {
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
                | SaveLayout
                | Preset(_) | SavePreset(_) | Device(_) | Zoom(_) | SafeArea | Desk(_)
                | SplitPanels(_)
                | FullDrawer
                | DockTools
                | CameraSpeed(_)
                | CloseWindow
                | Hub
                | NewProject
                | Step
                | Stop
                | View(_)
                | Reload
                | Expand
                | Bottom(_)
                | ToggleDrawer(_)
                | Profiler
                | RevealSource
                | OpenSource
                | CodeProject
                | OpenAsset
                | RevealAsset
                | CopyAssetPath
                | ReferenceGraph
                | AutoSync
                | ProjectColumns(_)
                | ProjectFilter(_)
                | ProjectList(_)
                | CollapseFolders
                | SelectAll
                | Enabled
                | SetLayer(_)
                | Hide
                | ShowAll
                | Isolate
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
                | RestartBridge
                | DismissRecovery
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
                    Undo => self.doc.undo || s.world.draft(),
                    Redo => self.doc.redo,
                    Paste => s.copied,
                    Backup | RestoreBackup => self.doc.project_explicit,
                    Classic => self.classic.is_some(),
                    Pause | Step => s.playing,
                    _ => true,
                };
            let checked = match action {
                World(mode) => s.world.mode == Some(mode),
                View(game) => s.game == game,
                Bottom(console) | ToggleDrawer(console) => {
                    !self.wide && !s.drawer_closed && !s.profiling && s.source.is_none() && s.console == console
                }
                Profiler => !self.wide && s.profiling,
                Palette => s.placement_palette,
                Expand => self.wide,
                Grid => self.grid,
                Wire => self.display.mode == view_tools::Mode::Wire,
                Live => self.live,
                Snap => s.snap,
                Pivot => s.center_pivot,
                LocalAxes => s.local_axes,
                Isolate => s.isolated,
                AutoSync => !s.links.paused,
                CameraSpeed(i) => s.layout.speed_index == i,
                Preset(i) => s.layout.preset == i,
                Device(i) => s.layout.device == i,
                Zoom(i) => s.layout.zoom == i,
                SafeArea => s.layout.safe_area,
                FullDrawer => s.layout.full_drawer,
                DockTools => s.layout.toolbar_docked,
                SplitPanels(split) => s.layout.split() == split && !s.layout.details_left,
                ProjectColumns(one) => s.assets.tree.one_column == one,
                ProjectList(list) => (s.assets.tree.zoom < 0.1) == list,
                ProjectFilter(term) => s.assets.filter == term && !s.assets.embedded,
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
        let view_options = || {
            vec![
                item("显示网格\tG", Grid),
                item("包围盒中心轴心", Pivot),
                item("局部坐标轴", LocalAxes),
                item("临时隐藏所选\tH", Hide),
                item("隔离所选\tI", Isolate),
                item("显示全部\tShift+H", ShowAll),
                item("线框模式", Wire),
                item("实时渲染", Live),
                item("重置视角\tHome", Home),
            ]
        };
        match kind {
            super::Menu::Modes => vec![
                item("选择与移动\tShift+1", Tool(super::Tool::Move)),
                item("快速放置", Palette),
                Separator,
                item("地形雕刻\tShift+2", World(world::Mode::Terrain)),
                item("植被绘制\tShift+3", World(world::Mode::Foliage)),
                item("样条路径\tShift+4", World(world::Mode::Spline)),
                item("白盒建模\tShift+5", World(world::Mode::Blocks)),
                item("模型工作台…", ModelStudio),
                Group("独立草图窗口", vec![
                    item("地形雕刻…", Workspace("terrain")),
                    item("植被绘制…", Workspace("foliage")),
                    item("样条路径…", Workspace("spline")),
                    item("白盒建模…", Workspace("blocks")),
                ]),
                Separator,
                item("属性矩阵…", Workspace("matrix")),
                item("分区地图与图层…", Workspace("regions")),
                item("场景差异与合并…", Workspace("changes")),
                item("多轨时间轴与运镜…", Workspace("sequence")),
            ],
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
            super::Menu::Device => layout::DEVICES.iter().enumerate()
                .map(|(i,(label,_))| item(label, Device(i))).collect(),
            super::Menu::Zoom => layout::ZOOMS.iter().enumerate()
                .map(|(i,(label,_))| item(label, Zoom(i))).collect(),
            super::Menu::CameraSpeed => layout::SPEEDS.iter().enumerate()
                .map(|(i,(label,_))| item(label, CameraSpeed(i))).collect(),
            super::Menu::Window | super::Menu::Layout => {
                let mut entries = vec![
                    Group("切换工作区", layout::PRESETS.iter().enumerate()
                        .map(|(i,label)| item(label, Preset(i))).collect()),
                    Group("将当前布局保存到", layout::PRESETS.iter().enumerate()
                        .map(|(i,label)| item(label, SavePreset(i))).collect()),
                    Separator,
                    item("关卡视口", View(false)),
                    item("游戏", View(true)),
                    item("内容浏览器\tCtrl+Space", ToggleDrawer(false)),
                    item("输出日志", Bottom(true)),
                    item("帧分析\tF8", Profiler),
                    item("场景性能体检", ScenePerformance),
                    item("动画控制器", AnimationController),
                    item("天空与环境", SkySettings),
                    item("布景与灯光", SceneDirector),
                    item("布料权重笔刷…", SurfaceTools("fabric")),
                    item("烘焙所选网格距离场", SurfaceTools("distance")),
                    item("贴图驻留与上传…", SurfaceTools("maps")),
                    Separator,
                    item("属性对照窗口", Desk(team::Panel::Compare)),
                    item("浮动日志与帧详情", Desk(team::Panel::Trace)),
                    item("项目场景 · 多窗口编辑", Desk(team::Panel::Scenes)),
                    item("版本控制 · Git 更改", Desk(team::Panel::Changes)),
                    Separator,
                ];
                if matches!(kind, super::Menu::Window) {
                    entries.push(Group("场景视图", view_options()));
                }
                entries.extend([
                    item("最大化视口\tShift+Space", Expand),
                    item("固定视口工具栏", DockTools),
                    Separator,
                    item("大纲和细节停靠在右侧", SplitPanels(false)),
                    item("左侧大纲，右侧细节", SplitPanels(true)),
                    item("底部面板占满窗口宽度", FullDrawer),
                    Separator,
                    item("保存为启动布局", SaveLayout),
                    item("恢复默认布局", ResetLayout),
                ]);
                if matches!(kind, super::Menu::Window) {
                    entries.extend([
                        Separator,
                        item("检查项目脚本\tF6", Diagnose),
                        item("完整编辑器", Classic),
                    ]);
                }
                entries
            }
            super::Menu::ViewCamera => self.camera_menu(),
            super::Menu::ViewShading => self.shading_menu(),
            super::Menu::ViewShow => self.show_menu(),
            super::Menu::ViewComposition => self.composition_menu(),
            super::Menu::SnapSteps => self.snap_menu(),
            super::Menu::ViewOptions => {
                let mut entries = if s.game {
                    vec![item("实时渲染", Live)]
                } else {
                    view_options()
                };
                entries.push(item("天空与环境", SkySettings));
                entries.push(item("布景与灯光", SceneDirector));
                if s.can_preview_camera() {
                    entries.push(Separator);
                    if s.can_edit_views() {
                        entries.push(Group("视角与摄像机", self.camera_menu()));
                    }
                    entries.extend([Group("视图模式", self.shading_menu()),
                        Group("显示", self.show_menu()), Group("构图", self.composition_menu())]);
                    entries.push(Group("吸附步长", self.snap_menu()));
                    entries.extend(self.view_menu());
                }
                entries.extend([Separator, item("固定视口工具栏", DockTools),
                    item("最大化视口\tShift+Space", Expand)]);
                entries
            }
            super::Menu::Help => vec![item("操作指南\tF1", Guide), item("关于淬光 Studio", About)],
            super::Menu::ProjectOptions => vec![
                item("单栏布局", ProjectColumns(true)),
                item("双栏布局", ProjectColumns(false)),
                Separator,
                item("列表", ProjectList(true)),
                item("缩略图", ProjectList(false)),
                Separator,
                item("折叠所有文件夹", CollapseFolders),
                item("自动同步关联资源", AutoSync),
                item("在资源管理器中显示", RevealAsset),
                item("刷新\tCtrl+R", Refresh),
            ],
            super::Menu::AssetTypes => std::iter::once(item("全部类型", ProjectFilter("")))
                .chain(project::ASSET_TYPES.iter().map(|&(label, term)| item(label, ProjectFilter(term))))
                .collect(),
            super::Menu::Projects => vec![
                item("新建项目…", NewProject),
                item("打开项目文件夹…", Project),
                item("打开项目文件…", Open),
                Separator,
                item("打开 C# 工程", CodeProject),
            ],
            super::Menu::Assets | super::Menu::AssetContext => self.organizer_menu(kind, target),
            super::Menu::Create | super::Menu::Root | super::Menu::Context => {
                object_menu::items(kind)
            }
            super::Menu::Layers => object_menu::layers(&self.doc, s.playing),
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
        track_menu(menu, owner, None)
    }
}

// Takes ownership of the popup, including all attached submenus.
pub(super) unsafe fn track_menu(
    menu: HMENU,
    owner: HWND,
    anchor: Option<(i32, i32)>,
) -> Option<usize> {
    unsafe {
        let mut p = windows_sys::Win32::Foundation::POINT::default();
        let mut info = WINDOWINFO {
            cbSize: std::mem::size_of::<WINDOWINFO>() as u32,
            ..Default::default()
        };
        // Toolbar anchors are client pixels. Context menus follow the pointer.
        if let Some((x, y)) = anchor
            && GetWindowInfo(owner, &mut info) != 0
        {
            p.x = info.rcClient.left + x;
            p.y = info.rcClient.top + y;
        } else {
            GetCursorPos(&mut p);
        }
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
        if !self.inspector_ready() {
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
        if prop.value.as_str() != Some(value.as_str()) || self.doc.mixed(index, prop) == Some(true) {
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

    pub(crate) fn toggle_plane_view(&mut self) {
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

    pub fn set_tool(&mut self) {
        self.abort_gesture();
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
        let Some(op) = asset_menu::apply_op(path) else { return false };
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
        assets.entries().get(self.session.selected_asset?)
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
            file.and_then(|p| self.session.assets.entries().iter().position(|e| e.path == p));
    }

    pub fn open_selected(&mut self, w: &Window, cx: &mut Context<Self>) {
        let Some(entry) = self.selected_file().cloned() else {
            return;
        };
        self.session.assets.shortcuts.visit(entry.path.clone());
        self.session.assets.shortcuts.folder_selected = false;
        if entry.icon == "folder" {
            self.session.selected_asset = None;
            self.session.assets.go(entry.path);
        } else if entry.media {
            self.wide = false;
        } else if entry.openable || project::resource_extension(&entry.path) == Some(".prefab") {
            self.open_asset(&entry.path, w, cx);
        } else {
            cx.reveal_path(&entry.path);
        }
    }

    fn animation_controller(&mut self, cx: &mut Context<Self>) {
        let file = self.selected_file()
            .filter(|item| project::resource_extension(&item.path) == Some(".cgstate"))
            .map(|item| item.path.clone())
            .or_else(|| self.doc.nodes.get(self.doc.id)?.controller.clone());
        if let Some(path) = file {
            self.edit_resource(&path, cx);
        } else {
            self.begin_asset(NewAsset::Resource(".cgstate"));
        }
    }

    pub fn edit_resource(&mut self, path: &Path, cx: &mut Context<Self>) {
        if !path.is_file() {
            self.error("资源已移走。");
            return;
        }
        let controller = project::resource_extension(path) == Some(".cgstate");
        let model = self.doc.nodes.get(self.doc.id).filter(|_| controller)
            .and_then(|node| node.animation_source.as_deref());
        let job = json!({"path":path,"animationSource":model});
        match self.send_to_assets(job, cx) {
            Ok(()) if links::supported(path) => {
                let how = if self.session.links.paused {
                    "自动同步已暂停，可右键资源更新关联对象。"
                } else {
                    "首次使用请拖到目标对象，之后保存资源会自动同步。"
                };
                self.log(format!("已打开 {}   ·   {how}", path.file_name().unwrap_or_default().to_string_lossy()));
            }
            Ok(()) => self.log(format!("正在资源编辑器中打开 {}", path.display())),
            Err(err) => self.error(format!("无法打开资源，{err}")),
        }
    }

    pub fn open_asset(&mut self, path: &Path, w: &Window, cx: &mut Context<Self>) {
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
        } else if matches!(ext.as_str(), "cgs" | "cgproject") {
            if !self.doc.dirty() || confirm_discard(w) {
                self.stop_flight();
                self.recovery_prompt = None;
                self.opening = Self::scene_label(path);
                self.status = "正在加载…".into();
                self.load_request(json!({"op":"load","path":path}));
            }
        } else if ext == "cgvolume" {
            match std::process::Command::new("notepad.exe").arg(path).spawn() {
                Ok(_) => self.log("已打开后处理配置。保存后会同步到已关联的对象。"),
                Err(error) => self.error(format!("无法打开后处理配置，{error}")),
            }
        } else if project::resource_extension(path).is_some() {
            self.edit_resource(path, cx);
        } else if model_studio::supported(path) {
            self.open_model_studio(Some(path), cx);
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
                    "在模型工作台中打开"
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
                    } else if import && !model_studio::supported(path) {
                        Err("请选择 CGMODEL 工程或 FBX、OBJ、GLB、glTF 模型文件。".into())
                    } else {
                        Ok(path.clone())
                    };
                    match file {
                        Ok(p) => s.open_asset(&p, w, cx),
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
        self.session.drawer_closed = false;
        if self.session.profiling {
            if let Some(p) = self.session.profile.as_mut() { p.freeze(); }
            self.session.perf.armed = None;
            self.session.perf.inspection = None;
            self.session.perf.diagnostics = None;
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
        self.act_at(action, None, w, cx);
    }

    pub fn act_at(
        &mut self,
        action: Action,
        anchor: Option<Point<Pixels>>,
        w: &mut Window,
        cx: &mut Context<Self>,
    ) {
        use Action::*;
        if !matches!(action, Place(_) | Snap | SetSnapSteps(_) | Menu(super::Menu::SnapSteps) | Grid | Wire) && self.session.place_kind.take().is_some() {
            self.cancel_placement();
        }
        if matches!(action, RestartBridge) {
            self.auto_restarts = 0;
            self.restart_bridge(cx);
            cx.notify();
            return;
        }
        if matches!(action, DismissRecovery) {
            self.recovery_prompt = None;
            cx.notify();
            return;
        }
        if self.loading || self.session.busy || self.saving {
            return;
        }
        if self.session.world.mode.is_some() {
            self.cancel_world_pointer();
            let exit = matches!(action, Tool(_) | Axis(_) | Place(_) | Palette | View(true) | PlaneView | Tiles(_)
                | Play | New | Open | Project | NewProject | Hub | Workspace(_) | Dialog(_)
                | AnimationController | SkySettings | SceneDirector | Create(_) | CreateChild(_) | SelectAll | Delete | Duplicate
                | Menu(super::Menu::Components) | Import | Paste | OpenAsset | ApplyAsset);
            if (exit || matches!(action,World(mode) if Some(mode)!=self.session.world.mode))
                && !self.confirm_world_change(w) {return;}
            if matches!(action,Save|SaveAs|Backup|Redo) && self.hold_world_draft() {
                cx.notify();
                return;
            }
            if exit {self.exit_world();}
        }
        self.stop_flight();
        if self.session.playing && matches!(action, Play | Stop | Pause | Step | Reload | View(_)) {
            self.cancel_inspector_input();
        }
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
                self.asset_target()
            } else {
                None
            };
            let items = self.menu_items(kind, target.as_deref());
            let anchor = anchor.map(|p| {
                let physical = |v: Pixels| (f32::from(v) * w.scale_factor()).round() as i32;
                (physical(p.x), physical(p.y))
            });
            // TrackPopupMenu runs a nested Windows message loop. Release the
            // editor and window borrows before it can dispatch another close.
            cx.spawn_in(w, async move |this, cx| {
                let Ok(owner) = this.update_in(cx, |_, w, _| viewport::native_id(w)) else {
                    return;
                };
                if let Some(chosen) = native_menu::choose_at(owner, &items, anchor) {
                    let _ = this.update_in(cx, |s, w, cx| {
                        if let Some(path) = target.as_ref()
                            && s.asset_target().as_ref() != Some(path)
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
            self.error("请先停止运行再执行此操作。");
            cx.notify();
            return;
        }
        self.session.text = None;
        let id = self.doc.id;
        if matches!(action, Tool(_) | Axis(_) | World(_) | Place(_) | View(true) | Play | Open |
            Delete | Duplicate | New | OpenAsset | ApplyAsset | SelectAll | Paste | Create(_) | CreateChild(_)) {
            self.exit_tiles();
        }
        match action {
            Tiles(tool) => self.tile_tool(tool),
            CloseWindow => {
                // Route through the ordinary window close handler, including its save prompt.
                unsafe { PostMessageW(viewport::native_id(w), WM_CLOSE, 0, 0) };
            }
            Guide | About => {
                let text = if matches!(action, Guide) {
                    "场景编辑    Q / W / E / R 切换工具，F 聚焦，G 显示网格\n\
                     视口    O 切换投影，Shift+G 纯净视图，Alt+1 / 2 / 3 光照、线框、无光照\n\
                     右键转向，WASD 移动，Q / E 升降，Shift 加速\n\
                     空白处拖动框选，向右选中心，向左选相交物体，Ctrl 切换，Shift 追加\n\
                     H 临时隐藏，Shift+H 恢复全部，I 隔离或退出隔离\n\
                     「模式」打开地形、植被、样条、白盒建模、属性矩阵和多轨时间轴\n\
                     在内容浏览器中选择「＋ → 新建 FBX 模型」，或双击已有模型打开工作台。\n\
                     拖动 OBJ、GLB 或 glTF 到视口，或右键选择「添加到场景」放置模型。\n\
                     拖动时 Ctrl 吸附，Esc 取消。切换中心或各自轴心后可整组旋转与缩放\n\
                     Ctrl+Shift+A 添加组件，Ctrl+S 保存，Ctrl+Alt+S 备份\n\n\
                     Ctrl+P 运行或停止，Ctrl+Shift+P 暂停，Ctrl+Alt+P 单步\n\
                     Shift+F1 释放鼠标，单击游戏画面恢复控制。运行时的细节修改在停止后还原。\n\
                     Ctrl+Space 展开或收起内容浏览器，F6 检查脚本，F8 查看帧分析\n\n\
                     Ctrl+Shift+B 打开构建设置，Ctrl+B 打开构建并运行\n\
                     在「编辑」中打开项目设置和首选项，按 Ctrl+F 搜索。".to_owned()
                } else {
                    format!("淬光 Studio    CuiGuang Engine 1.0 Preview\n\nWindows x64    ·    Direct3D 11\n{}", self.doc.device)
                };
                let body = text.encode_utf16().chain(Some(0)).collect::<Vec<_>>();
                // SAFETY: both UTF-16 strings are terminated and live through this modal call.
                unsafe { MessageBoxW(viewport::native_id(w), body.as_ptr(), windows_sys::w!("淬光 Studio"), MB_OK | MB_ICONINFORMATION) };
            }
            Desk(kind) => self.float_panel(kind, cx),
            Device(i) if i < layout::DEVICES.len() => self.session.layout.device = i,
            Zoom(i) if i < layout::ZOOMS.len() => self.session.layout.zoom = i,
            SafeArea => self.session.layout.safe_area = !self.session.layout.safe_area,
            Preset(i) if i < layout::PRESETS.len() => {
                self.wide = false;
                self.display_bottom(i == 2);
                self.session.load_workspace(i);
                self.log(format!("工作区已切换到「{}」", layout::PRESETS[i]));
            }
            SavePreset(i) if i < layout::PRESETS.len() => {
                match self.session.save_workspace(i) {
                    Ok(()) => self.log(format!("已保存「{}」布局", layout::PRESETS[i])),
                    Err(e) => self.error(format!("布局保存失败，{e}")),
                }
            }
            ResetLayout => {
                self.wide = false;
                self.display_bottom(false);
                self.session.layout = layout::Layout::level();
                (self.session.outliner, self.session.right, self.session.bottom) = Session::DEFAULT_LAYOUT;
                self.session.assets.tree = project::Tree::default();
                self.browse_folder(self.session.assets.root.clone());
            }
            SaveLayout => match self.session.save_layout() {
                Ok(()) => self.log("当前布局已保存，下次启动时生效。"),
                Err(error) => self.error(format!("无法保存布局，{error}")),
            },
            SplitPanels(split) => {
                self.wide = false;
                self.session.layout.tree_left = split;
                self.session.layout.details_left = false;
                self.session.layout.details_first = false;
            }
            FullDrawer => {
                self.wide = false;
                self.session.drawer_closed = false;
                self.session.layout.full_drawer = !self.session.layout.full_drawer;
            }
            DockTools => self.session.layout.toolbar_docked = !self.session.layout.toolbar_docked,
            CameraSpeed(i) if i < layout::SPEEDS.len() => self.session.layout.speed_index = i,
            New | Demo if !self.doc.dirty() || confirm_discard(w) => {
                self.recovery_prompt = None;
                self.opening = if matches!(action, New) { "新场景" } else { "云霞渡" }.into();
                self.load_request(if matches!(action, New) {
                    json!({"op":"new"})
                } else {
                    json!({"op":"load","path":""})
                });
            }
            NewProject | Hub => super::hub::open(cx,matches!(action,NewProject)),
            Open | Project | Import => {
                self.prompt_open(matches!(action, Project), matches!(action, Import), w, cx)
            }
            RecoverLatest => self.recover_latest_backup(w),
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
            World(mode) => self.activate_world(mode),
            Workspace(mode) => {
                let owner = viewport::native_id(w) as isize;
                self.request(json!({"op":"workspace","mode":mode,"ids":self.doc.ids(),"owner":owner}));
            }
            Palette => {
                self.session.placement_palette = !self.session.placement_palette;
                if self.session.placement_palette {
                    self.wide = false;
                }
            }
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
            Focus if self.session.world.mode.is_some() => self.world_phase("focus",None),
            EditView(command) => self.edit_view(command),
            ViewTool(command) => self.view_tool(command),
            Focus => self.viewport.post(json!({"op":"focus"})),
            Align => self.request(json!({"op":"alignCamera"})),
            SetLayer(layer) if self.inspector_ready() && id < self.doc.nodes.len()
                && self.doc.selected_layer() != Some(layer) => {
                self.request(json!({"op":"layer","ids":self.doc.ids(),"id":id,"value":layer}));
            }
            Enabled if self.session.playing || !self.doc.group.is_empty() => {
                self.request(json!({"op":"enabled","id":id,"ids":self.doc.ids(),"value":!self.doc.nodes[id].state.enabled}));
            }
            Reset if !self.doc.group.is_empty()=>self.request(json!({"op":"reset","ids":self.doc.ids()})),
            Enabled => self.change(|state| state.enabled = !state.enabled),
            Reset => self.change(|state| state.values = [0., 0., 0., 0., 0., 0., 1., 1., 1.]),
            Undo if self.session.world.draft() => self.world_phase("back",None),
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
            SetSnapSteps(steps) => {
                self.session.snap_steps = steps;
                if steps.is_some() { self.session.snap = true; }
            }
            Pivot | LocalAxes => {
                if matches!(action, Pivot) { self.session.center_pivot ^= true; }
                else { self.session.local_axes ^= true; }
                self.sync_pivot();
            }
            Hide => self.set_visibility("hide",self.doc.ids()),
            ShowAll => self.set_visibility("all",vec![]),
            Isolate => self.set_visibility(if self.session.isolated {"restore"} else {"isolate"}, self.doc.ids()),
            Place(shape) => {
                if self.session.game { self.act(View(false), w, cx); }
                self.session.place_kind = Some(shape);
                self.status = "移动到视口预览 · 单击放置 · Ctrl 吸附 · Esc 取消".into();
            }
            PlaneView => self.toggle_plane_view(),
            Grid => self.set_grid(!self.grid),
            Wire => {
                use view_tools::Mode;
                let mode = if self.display.mode == Mode::Wire { Mode::Lit } else { Mode::Wire };
                self.view_tool(view_tools::Command::Shading(mode));
            }
            Live | Projection => {
                let (op, field) = match action {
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
            OrganizeAsset(op) => self.organize_asset(op, w, cx),
            OpenAsset => self.open_selected(w, cx),
            ModelStudio => self.open_model_studio(None, cx),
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
            ReferenceGraph => {
                if let Some(entry) = self.selected_file() {
                    self.viewport.post(json!({"op":"referenceGraph","path":entry.path}));
                }
            }
            SyncLinked => {
                if let Some(entry) = self.selected_file() {
                    self.viewport.post(json!({"op":"refreshLinks","root":self.doc.project_root,
                        "manual":true,"paths":[entry.path]}));
                }
            }
            AutoSync => {
                self.session.links.paused = !self.session.links.paused;
                self.session.links.reset();
                self.log(if self.session.links.paused {
                    "已暂停自动同步。可右键资源手动更新场景中的关联对象。"
                } else {
                    "已开启自动同步，下次保存资源时会刷新场景中的关联对象。"
                });
            }
            ProjectColumns(one) => {
                self.session.assets.tree.one_column = one;
                self.browse_folder(self.session.assets.folder.clone());
            }
            ProjectFilter(term) => {
                self.session.assets.embedded = false;
                self.set_asset_search(term.into());
            }
            ProjectList(list) => {
                self.session.assets.tree.one_column = false;
                self.session.assets.tree.zoom = if list { 0. } else { 0.51 };
                self.refresh_assets();
            }
            CollapseFolders => {
                self.session.assets.tree.collapse();
                self.refresh_assets();
            }
            RevealAsset => {
                let a = &self.session.assets;
                let item = self.selected_file();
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
            RefreshPrefab=>{
                let owner = viewport::native_id(w) as isize;
                self.request(json!({"op":"workspace","mode":"prefab","ids":[id],"owner":owner}));
            }
            RevertPrefab=>self.request(json!({"op":"revertPrefab","id":id})),
            KeepTransforms(position) if self.session.playing=>{
                self.request(json!({"op":"keepTransforms","ids":self.doc.ids(),"positionOnly":position}));
            }
            Copy => {
                self.request(json!({"op":"copyObjects","id":id,"ids":self.doc.ids()}));
            }
            Paste => {
                if self.session.copied { self.request(json!({"op":"pasteObjects"})); }
                else { self.log("请先复制场景对象。"); }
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
            Search => {
                self.wide = false;
                self.begin_text(Field::Search, self.doc.filter.clone());
            }
            Remove(index) => self.request(json!({"op":"removeComponent","id":id,"ids":self.doc.ids(),"index":index})),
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
            ToggleDrawer(console) => {
                let close = !self.wide && !self.session.drawer_closed && !self.session.profiling
                    && self.session.console == console;
                self.wide = false;
                self.display_bottom(console);
                self.session.drawer_closed = close;
                self.session.assets.tree.focus = false;
            }
            AnimationController => self.animation_controller(cx),
            SceneDirector => self.toggle_director(),
            SurfaceTools(tool) => {
                if self.session.playing && tool != "maps" { self.error("请先退出运行模式。"); return; }
                let owner=viewport::native_id(w) as isize;
                self.request(json!({"op":"surfaceTools","tool":tool,"owner":owner}));
            }
            SkySettings => {
                self.session.director.open=false;
                self.request(json!({"op":"skySettings"}));
            }
            Diagnose=>{
                self.wide=false;
                self.display_bottom(true);
                self.session.logs.retain(|l| !l.diagnostic);
                self.session.log_view.total_errors = 0;
                self.log("正在检查 Assets 下的 C# 脚本…");
                self.request(json!({"op":"diagnose"}));
            }
            ScenePerformance=>self.inspect_performance(),
            Profiler=>{
                self.wide=false;
                self.session.drawer_closed=false;
                if self.session.profiling{self.display_bottom(self.session.console);}
                else{
                    self.session.profiling=true;
                    if self.session.review.is_none() {
                        self.viewport.post(json!({"op":"profile","value":true}));
                    }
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
                self.session.thumbnails.changed(&[]);
                self.session.models.changed(&[]);
                self.refresh_assets();
                if self.doc.project_explicit {
                    self.viewport.post(json!({"op":"refreshTables"}));
                }
            }
            Clear => {
                self.session.logs.clear();
                self.session.log_view.total_errors = 0;
            }
            _ => {}
        }
        cx.notify();
    }

    pub fn key(&mut self, event: &KeyDownEvent, window: &mut Window, cx: &mut Context<Self>) {
        let stroke = &event.keystroke;
        let k = stroke.key.as_str();
        let m = stroke.modifiers;
        if self.session.playing && m.control && k == "p" && !event.is_held {
            self.cancel_inspector_input();
        }
        if k == "escape" && self.session.tiles.target.is_some() && self.session.text.is_none() && self.entry.is_none() {
            self.exit_tiles();
            self.status = "已退出瓦片绘制".into();
            cx.notify();
            return;
        }
        if k == "escape" && self.session.place_kind.take().is_some() {
            self.cancel_placement();
            self.status = "已取消放置".into();
            cx.notify();
            return;
        }
        if k == "escape" && self.session.gesture.is_some() {
            self.abort_gesture();
            cx.notify();
            return;
        }
        if k == "escape" && cx.stop_active_drag(window) {
            self.cancel_placement();
            cx.notify();
            return;
        }
        if k == "escape" && self.session.docking.take().is_some() {
            cx.notify();
            return;
        }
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
        if self.selected_model_part().is_some()
            && matches!((stroke.modifiers.control, k), (false, "delete" | "f2") | (true, "x" | "d"))
        {
            self.status = "这是模型子资源，请先选中模型本身。".into();
            cx.notify();
            return;
        }
        if k == "escape" && !self.session.playing && self.selected_file().is_some() && !self.wide {
            self.dismiss_media();
            self.session.selected_asset = None;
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
                        self.set_axis_value(axis,n,true);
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
        if self.session.playing && self.session.game && m.shift && k == "f1" {
            self.release_game_input();
            cx.notify();
            return;
        }
        if self.accepts_game_input()
            && !matches!(k, "escape" | "f1" | "f8")
            && !(m.control && k == "p")
        {
            if !self.session.composing {
                self.game_modifiers();
                if let Some(key) = game_key(k) {
                    self.game_button(&key, true);
                }
                // GPUI filters control characters from WM_CHAR.
                if k == "backspace" {
                    self.viewport.post(json!({"op":"text","text":"\u{8}"}));
                }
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
        if self.session.assets.tree.focus && !self.wide && !self.session.drawer_closed && !self.session.console
            && !self.session.profiling && self.project_key(k, m.control, window, cx) {
            cx.notify();
            return;
        }
        if self.world_key(event, window, cx) {return;}
        if !m.control && self.session.can_preview_camera()
            && let Some(command) = view_tools::shortcut(k, m.alt, m.shift)
        {
            if !event.is_held { self.act(Action::ViewTool(command), window, cx); }
            return;
        }
        if !m.shift && !event.is_held
            && let Some(command) = views::shortcut(k, m.control, m.alt)
            && self.session.allows_view_command(command)
        {
            self.act(Action::EditView(command), window, cx);
            return;
        }
        let action = match (m.control, k) {
            (true, "space") if !event.is_held => Action::ToggleDrawer(false),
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
            (_, "escape") if self.session.playing => Action::Stop,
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
            (false, "o") if self.session.can_edit_views() && !event.is_held => Action::Projection,
            (false, "h") if m.shift => Action::ShowAll,
            (false, "h") => Action::Hide,
            (false, "i") if !event.is_held => Action::Isolate,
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
        if let Some(key) = game_key(&event.keystroke.key) {
            self.game_button(&key, false);
        }
    }

    pub fn release_keys(&mut self) {
        self.session.tiles.points.clear();
        self.cancel_world_pointer();
        self.abort_gesture();
        self.session.place_kind = None;
        self.session.docking = None;
        self.session.resize = None;
        self.stop_flight();
        self.drag = None;
        self.session.orbit = false;
        self.session.gesture = None;
        self.session.cursor.release();
        self.session.composing = false;
        self.session.held.clear();
        if self.session.playing {
            self.viewport.post(json!({"op":"clearInput"}));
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
        if self.viewport.over_preview(event.position) { return; }
        if self.session.game {
            if !self.viewport.bounds.get().contains(&event.position) {
                self.release_game_input();
                cx.notify();
                return;
            }
            self.session.game_released = false;
            if self.accepts_game_input() {
                self.session.cursor.capture(&self.viewport);
                self.game_modifiers();
                let bounds = self.viewport.bounds.get();
                let p = event.position - bounds.origin;
                self.game_button(play_input::mouse_name(event.button), true);
                let op = if event.button == MouseButton::Left { "click" } else { "pointer" };
                self.viewport.post(
                    json!({"op":op,"x":p.x/bounds.size.width,"y":p.y/bounds.size.height}),
                );
            }
            cx.notify();
            return;
        }
        if self.looking() {
            return;
        }
        if self.tile_press(event) || self.world_press(event) {
            cx.notify();
            return;
        }
        if let Some(shape) = self.session.place_kind.take() {
            if event.button == MouseButton::Left {
                self.place_shape(shape, event.position, event.modifiers.control, true);
            } else {
                self.cancel_placement();
            }
            cx.notify();
            return;
        }
        if event.button != MouseButton::Left
            || event.modifiers.alt
            || self.session.tool == Tool::Pan
        {
            self.drag = Some((event.button, event.position));
            // A short left click with the hand tool can operate the orientation
            // overlay. Keep ordinary panning immediate outside its corner.
            let bounds = self.viewport.bounds.get();
            let orientation = event.button == MouseButton::Left
                && self.session.tool == Tool::Pan
                && self.session.before_2d.is_none()
                && bounds.right() - event.position.x < px(110.)
                && event.position.y - bounds.top() < px(110.);
            self.session.context_click = ((event.button == MouseButton::Right || orientation)
                && self.session.world.mode.is_none()
                && !self.session.playing
                && !event.modifiers.alt)
                .then_some(event.position);
            self.session.orbit = event.modifiers.alt
                && event.button == MouseButton::Left
                && self.session.before_2d.is_none();
        } else {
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
            // Sample V on mouse-down so releasing the key cannot change an active drag.
            let vertex = self.session.tool == Tool::Move && !event.modifiers.control
                && !self.session.playing && self.session.ui_rect.is_none()
                && unsafe { windows_sys::Win32::UI::Input::KeyboardAndMouse::GetKeyState(b'V' as i32) } < 0;
            if vertex { self.status = "顶点吸附  ·  拖至另一物体顶点，绿色方框表示命中，Esc 取消".into(); }
            self.session.gesture = Some(Gesture {
                vertex,
                dpi,
                handle: if vertex { handles::Hit::Center } else { hit },
                ui: self
                    .session
                    .ui_rect
                    .filter(|_| self.session.tool == Tool::Move && self.doc.group.is_empty())
                    .and_then(|rect| rect.hit(self.doc.id, x, y, dpi, hit)),
                start: event.position,
                changed: false,
            });
        }
        cx.notify();
    }

    pub fn pointer_up(&mut self, e: &gpui::MouseUpEvent, w: &mut Window, cx: &mut Context<Self>) {
        if self.benchmark.is_some() {
            return;
        }
        self.game_button(play_input::mouse_name(e.button), false);
        if self.tile_release(e) || self.world_release(e) {cx.notify(); return;}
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
            if e.button == MouseButton::Left
                && self.session.context_click.take().is_some_and(|p| click_distance(p, e.position) < 4.)
            {
                let b = self.viewport.bounds.get();
                if b.contains(&e.position) {
                    let p = e.position - b.origin;
                    self.viewport.post(json!({
                        "op":"pick", "orientationOnly":true,
                        "x":p.x/b.size.width, "y":p.y/b.size.height
                    }));
                }
            }
            self.drag = None;
            self.session.orbit = false;
        }
        if e.button == MouseButton::Left {
            self.session.models.move_pointer(e.position, false);
            if let Some(mut drag) = self.session.docking.take() {
                drag.update(e.position, w.viewport_size());
                if let Some(target) = drag.target {
                    self.session.layout.place(drag.panel, target);
                }
            }
            self.finish_slider(e.position.x);
            self.finish_scrub();
            self.session.hierarchy_drag = None;
            self.session.resize = None;
            if let Some(drag) = self.session.gesture.take() {
                if drag.vertex { self.status = "顶点吸附结束".into(); }
                if drag.changed && drag.ui.is_none() {
                    if drag.handle == handles::Hit::Miss {
                        self.box_select(drag.start, e.position, true, e.modifiers);
                    } else {
                        self.viewport.post(json!({"op":"transformDrag","end":"commit"}));
                    }
                } else if !drag.changed && click_distance(e.position, drag.start) < 4. {
                    if let Some([x,y]) = asset_menu::viewport_point(self.viewport.bounds.get(), e.position) {
                        self.viewport.post(json!({"op":"pick","x":x,"y":y,
                            "ctrl":e.modifiers.control, "shift":e.modifiers.shift}));
                    }
                }
            }
        }
        cx.notify();
    }

    pub fn motion(&mut self, event: &MouseMoveEvent, w: &mut Window, cx: &mut Context<Self>) {
        if cx.has_active_drag() { self.session.place_kind = None; }
        if let Some(shape) = self.session.place_kind {
            self.place_shape(shape, event.position, event.modifiers.control, false);
            return;
        }
        if self.benchmark.is_some() {
            return;
        }
        if self.accepts_game_input() {
            if self.session.cursor.motion(&self.viewport) {
                return;
            }
            let bounds = self.viewport.bounds.get();
            if bounds.size.width > px(0.) && bounds.size.height > px(0.) {
                let p = event.position - bounds.origin;
                self.viewport.post(
                    json!({"op":"pointer","x":p.x/bounds.size.width,"y":p.y/bounds.size.height}),
                );
            }
        }
        if self.session.models.move_pointer(event.position, event.pressed_button == Some(MouseButton::Left)) {
            cx.notify();
            return;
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
        if let Some(drag) = self.session.docking.as_mut() {
            if event.pressed_button == Some(MouseButton::Left) {
                drag.update(event.position, w.viewport_size());
            } else {
                self.session.docking = None;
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
            let layout = self.session.layout;
            match panel {
                0 => self.session.outliner = original + if layout.details_first { -y } else { y },
                1 => self.session.right = original + if layout.details_left { x } else { -x },
                5 => self.session.layout.tree_width = original + if layout.tree_left { x } else { -x },
                3 => {
                    let sides = if layout.full_drawer { 0. } else { self.session.side_width() };
                    self.session.assets.tree.width = (original + x).clamp(
                        120., (f32::from(size.width) - sides - 226.).max(120.),
                    );
                }
                4 => {
                    self.session.assets.tree.zoom = (original + x / 72.).clamp(0., 1.);
                    self.session.assets.reveal.set(self.session.selected_asset);
                }
                2 => self.session.bottom = original - y,
                _ => return,
            }
            self.session.fit_panels(size.width.into(), size.height.into());
            cx.notify();
            return;
        }
        if self.tile_motion(event) || self.world_motion(event, cx) {return;}
        self.apply_motion(event, cx);
    }

    pub fn apply_motion(&mut self, event: &MouseMoveEvent, cx: &mut Context<Self>) {
        if self.looking() && event.pressed_button.is_none() {
            self.stop_flight();
            return;
        }
        let steps = self.snap_steps(event.modifiers.control);
        if let Some(scrub) = self.scrub.as_mut() {
            if !event.dragging() {
                self.finish_scrub();
                return;
            }
            let dx = f32::from(event.position.x) - scrub.start;
            if !scrub.changed && dx.abs() < 2. {
                return;
            }
            let a = scrub.axis;
            let value = scrub.before.values[a] + dx * [0.025, 0.5, 0.01][a / 3];
            let next = snap(value, steps[a / 3]);
            if !self.doc.ids().iter().any(|&i| self.doc.nodes[i].state.values[a] != next) { return; }
            let record = !scrub.changed;
            scrub.changed = true;
            self.set_axis_value(a, next, record);
            cx.notify();
        } else if let Some(g) = self.session.gesture.as_mut() {
            if !event.dragging() {
                self.abort_gesture();
                return;
            }
            let delta = event.position - g.start;
            let (dx, dy) = (f32::from(delta.x), -f32::from(delta.y));
            if !g.changed && dx.abs() + dy.abs() < 4. {
                return;
            }
            // Scene clicks can select a runtime object. Gizmo, marquee and
            // canvas drags are still edit-scene operations.
            if self.session.playing {
                self.session.gesture = None;
                return;
            }
            if g.vertex {
                let first = !g.changed;
                g.changed = true;
                let b = self.viewport.bounds.get();
                let start = g.start - b.origin;
                let end = event.position - b.origin;
                self.viewport.post(json!({"op":"transformDrag","first":first,"vertex":true,
                    "sx":f32::from(start.x)*g.dpi,"sy":f32::from(start.y)*g.dpi,
                    "tx":f32::from(end.x)*g.dpi,"ty":f32::from(end.y)*g.dpi}));
                return;
            }
            if let Some(drag) = g.ui {
                if drag.id != self.doc.id
                    || self.saving
                    || self.session.busy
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
            let first = !g.changed;
            g.changed = true;
            let Some((axis, dx, dy)) = g.handle.project(self.session.tool, dx, -dy) else {
                let start = g.start;
                self.box_select(start, event.position, false, event.modifiers);
                return;
            };
            let step = steps[match self.session.tool { Tool::Rotate => 1, Tool::Scale => 2, _ => 0 }];
            let dpi = if self.session.tool == Tool::Move { g.dpi } else { 1. };
            self.viewport.post(json!({"op":"transformDrag","first":first,
                "axis":axis.map_or(-1, |i| i as i32),"dx":dx*dpi,"dy":dy*dpi,"step":step}));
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
        "home" => "Home",
        "end" => "End",
        "insert" => "Insert",
        "delete" => "Delete",
        "pageup" => "PageUp",
        "pagedown" => "PageDown",
        _ if key.strip_prefix('f').and_then(|n| n.parse::<u8>().ok()).is_some_and(|n| (1..=24).contains(&n)) => {
            return Some(key.to_uppercase());
        }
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


#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn play_allows_inspection_and_visibility_only_among_scene_edits() {
        use Action::*;
        for action in [SelectAll, Enabled, Hide, Isolate, ShowAll, KeepTransforms(false)] {
            assert!(action.available_during_play());
        }
        for action in [Save, SaveAs, Undo, Redo, Delete, Create("cube"), Duplicate,
            Remove(0), Unparent, ApplyPrefab, Rename, InspectorRename] {
            assert!(!action.available_during_play());
        }
    }

    #[test]
    fn gameplay_keys_match_player_codes() {
        for (key, name) in [
            ("w", "W"), ("1", "D1"), ("f11", "F11"),
            ("pageup", "PageUp"), ("enter", "Return"), ("backspace", "Back"),
        ] {
            assert_eq!(game_key(key).as_deref(), Some(name));
        }
        assert!(game_key("f25").is_none());
    }

    #[test]
    fn dialog_pages_match_bridge_and_require_edit_mode() {
        for (page, key) in [
            (DialogPage::Build, "build"),
            (DialogPage::Run, "run"),
            (DialogPage::Project, "project"),
            (DialogPage::Layers, "layers"),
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
    fn transform_snap_steps_and_camera_plane_drag() {
        let [position, rotation, scale] = Preferences::default().steps(true);
        assert_eq!(snap(3.68, position), 3.5);
        assert_eq!(snap(-31., rotation), -30.);
        assert_eq!(snap(1.48, scale), 1.5);
        assert_eq!(snap(0.3125, 0.), 0.3125);
        assert_eq!(handles::Hit::Center.project(Tool::Move, 30., 20.), Some((None,30.,-20.)));
    }
}
