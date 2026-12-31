use super::*;
pub mod picker;
mod rect_transform;
use gpui::{
    AnyElement, CursorStyle, Div, FontWeight, Image, ImageFormat, MouseDownEvent, ScrollEvent,
    canvas, div, img, rgb, svg,
};
use std::sync::{Arc, LazyLock};

const BLACK: u32 = 0x1a1c1f;
const PANEL: u32 = 0x292b2f;
const HEAD: u32 = 0x34373c;
const EDGE: u32 = 0x181a1d;
const HOVER: u32 = 0x41464e;
const TEXT: u32 = 0xe4e7eb;
const SOFT: u32 = 0xb7bec7;
const MUTED: u32 = 0x939ca7;
const ACTIVE: u32 = 0x66aaff;
const CURRENT: u32 = 0x315579;
const GREEN: u32 = 0x78d7a3;
const RED: u32 = 0xf58e86;
const BLUE: u32 = 0x86b9ff;
const GOLD: u32 = 0xe1b66a;

fn row() -> Div {
    div().flex().flex_row().items_center()
}
fn column() -> Div {
    div().flex().flex_col()
}
fn label(text: impl Into<String>, color: u32) -> Div {
    div()
        .text_color(rgb(color))
        .whitespace_nowrap()
        .child(text.into())
}

pub(crate) fn logo(width: f32) -> impl IntoElement {
    static LOGO: LazyLock<Arc<Image>> = LazyLock::new(|| {
        let bytes = include_bytes!("../../CuiGuang.Editor/CuiGuang.ico");
        Arc::new(Image::from_bytes(ImageFormat::Ico, bytes.to_vec()))
    });
    img(LOGO.clone()).size(px(width)).flex_none()
}

pub(crate) fn icon(name: &str, color: u32, width: f32) -> impl IntoElement + use<> {
    let path = match name {
        "pin" => "M8 3h8M9 3v6l-4 5v1h14v-1l-4-5V3M12 15v6",
        "arrow" => "M4 12h15m-6-6 6 6-6 6",
        "back" => "M20 12H5m6-6-6 6 6 6",
        "history" => "M3 11A9 9 0 1 1 5 18 M3 5v6h6M12 7v5l4 2",
        "plus" => "M12 4v16M4 12h16",
        "pause" => "M8 5v14M16 5v14",
        "step" => "M5 5l11 7-11 7ZM19 5v14",
        "search" => "M3 10a7 7 0 1 1 14 0 7 7 0 1 1-14 0M15 15l6 6",
        "hand" => {
            "M5 11v-6a1.5 1.5 0 0 1 3 0v6-8a1.5 1.5 0 0 1 3 0v8-8a1.5 1.5 0 0 1 3 0v8-6a1.5 1.5 0 0 1 3 0v8l2-3a1.6 1.6 0 0 1 3 1l-4 8q-2 4-9 2Q5 19 5 11Z"
        }
        "rotate" => "M4 10a8 8 0 1 1 3 8M4 4v6h6M12 8v8M8 12h8",
        "scale" => "M5 11V5h14v14h-6M4 14h6v6H4ZM17 7l-6 6M12 7h5v5",
        "snap" => "M5 3v10a7 7 0 1 0 14 0V3h-4v10a3 3 0 1 1-6 0V3ZM5 8h4M15 8h4",
        "game" => "M5 7Q2 8 2 18l6-4h8l6 4Q22 8 19 7ZM8 9v4M6 11h4M15 11h.4M18 10h.4",
        "folder" => "M2 6q0-2 2-2h5l3 3h8q2 0 2 2v9q0 2-2 2H4q-2 0-2-2ZM3 10h18",
        "file" => "M5 3h10l5 5v13H5ZM14 3v6h6M9 13h7M9 17h5",
        "console" => "M3 4h18v16H3ZM7 9l3 3-3 3M13 15h4",
        "profile" => "M2 13h5l3-9 4 15 3-9 2 3h3",
        "image" => "M3 4h18v16H3ZM3 18l7-8 5 6 3-3 3 4M16 8h.1",
        "sphere" => {
            "M3 12a9 9 0 1 0 18 0 9 9 0 1 0-18 0ZM3 12q9-8 18 0-9 8-18 0ZM12 3q-8 9 0 18 8-9 0-18Z"
        }
        "audio" => "M4 9h4l6-5v16l-6-5H4ZM17 9q4 3 0 6M19 6q6 6 0 12",
        "video" => "M3 4h18v16H3ZM3 8h18M8 4l3 4M14 4l3 4M10 11v6l5-3Z",
        "script" => "M7 7l-5 5 5 5M17 7l5 5-5 5M14 4l-4 16",
        "close" => "M6 6l12 12M6 18 18 6",
        "eye" => "M2 12q10-14 20 0-10 14-20 0ZM9 12a3 3 0 1 0 6 0 3 3 0 1 0-6 0",
        "hide" => "M4 4l16 16M2 12q4-6 7-6M15 6q4 2 7 6M4 14q7 7 14 2",
        "more" => "M5 12h1M12 12h1M19 12h1",
        "trash" => "M4 6h16M9 6V3h6v3M6 6l1 15h10l1-15M10 10v7M14 10v7",
        "undo" => "M9 5 3 11l6 6M3 11h11q7 0 7 8",
        "redo" => "m15 5 6 6-6 6M21 11H10q-7 0-7 8",
        "open" => "M3 19V5h6l3 3h8v3M3 19l4-8h15l-4 8Z",
        "save" => "M4 4h12l4 4v12H4ZM8 4v5h7V4M8 20v-7h8v7",
        "focus" => "M3 9V4h5M16 4h5v5M21 15v5h-5M8 20H3v-5M8 12a4 4 0 1 0 8 0 4 4 0 1 0-8 0",
        "home" => "M3 11 12 3l9 8M6 9v11h12V9M10 20v-7h4v7",
        "grid" => "M3 3h18v18H3ZM9 3v18M15 3v18M3 9h18M3 15h18",
        "expand" => "M9 4H4v5M4 4l6 6M15 20h5v-5M20 20l-6-6M15 4h5v5M9 20H4v-5",
        "wire" => "M3 7 12 2l9 5v10l-9 5-9-5ZM3 7l9 5 9-5M12 2v20M3 17l9-5 9 5",
        "camera" => "M3 6h12v12H3ZM15 10l6-4v12l-6-4",
        "light" => {
            "M8 12a4 4 0 1 1 8 0 4 4 0 1 1-8 0M12 2v2M12 20v2M2 12h2M20 12h2M5 5l1.5 1.5M17.5 17.5 19 19M19 5l-1.5 1.5M6.5 17.5 5 19"
        }
        "layers" => "M3 7 12 2l9 5-9 5ZM3 12l9 5 9-5M3 17l9 5 9-5",
        "classic" => "M10 5H4v15h15v-6M13 4h7v7M20 4 10 14",
        "props" => "M3 6h4m5 0h9M3 12h11m5 0h2M3 18h4m5 0h9M8 4h3v4H8ZM15 10h3v4h-3ZM8 16h3v4H8Z",
        "down" => "m6 9 6 6 6-6",
        "right" => "m9 6 6 6-6 6",
        "reset" => "M4 9a8 8 0 1 1 0 6M4 3v6h6",
        "play" => "M6 4v16l14-8Z",
        "stop" => "M5 5h14v14H5Z",
        "check" => "m5 12 5 5L20 6",
        "move" => "M12 2v20M2 12h20M9 5l3-3 3 3M9 19l3 3 3-3M5 9l-3 3 3 3M19 9l3 3-3 3",
        _ => "M3 7 12 2l9 5v10l-9 5-9-5ZM3 7l9 5 9-5M12 12v10",
    };
    let source = format!(
        r#"<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><path d="{path}" fill="none" stroke="black" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"/></svg>"#
    );
    svg()
        .data(source.as_bytes())
        .size(px(width))
        .flex_none()
        .text_color(rgb(color))
}

fn node_icon(node: &document::Node) -> &'static str {
    match node.source.as_str() {
        "camera" => "camera",
        "light" => "light",
        _ if node.components.iter().any(|c| c == "CanvasComponent") => "grid",
        _ if node
            .components
            .iter()
            .any(|c| c == "RectTransformComponent") =>
        {
            "image"
        }
        _ if node
            .components
            .iter()
            .any(|c| c.ends_with("LightComponent")) =>
        {
            "light"
        }
        _ if node.components.iter().any(|c| c == "AudioSourceComponent") => "audio",
        _ if node.components.iter().any(|c| c == "ParticlesComponent") => "sphere",
        _ if node.meshes == 0 => "layers",
        _ => "cube",
    }
}

fn canvas_field(name: &str) -> &str {
    match name {
        "RenderMode" => "渲染模式",
        "RenderCamera" => "渲染摄像机",
        "PlaneDistance" => "平面距离",
        "OverrideSorting" => "覆盖排序",
        "SortingOrder" => "排序顺序",
        "ScaleMode" => "缩放模式",
        "ScaleFactor" => "缩放系数",
        "ReferenceResolution.X" => "参考宽度",
        "ReferenceResolution.Y" => "参考高度",
        "ScreenMatchMode" => "匹配模式",
        "MatchWidthOrHeight" => "宽高匹配",
        _ => name,
    }
}

fn canvas_choice<'a>(name: &str, value: &'a str) -> &'a str {
    match (name, value) {
        ("RenderMode", "ScreenSpaceOverlay") => "屏幕空间 - 覆盖",
        ("RenderMode", "ScreenSpaceCamera") => "屏幕空间 - 摄像机",
        ("RenderMode", "WorldSpace") => "世界空间",
        ("RenderCamera", "无") => "自动（主摄像机）",
        ("ScaleMode", "0") => "固定像素大小",
        ("ScaleMode", "1") => "随屏幕大小缩放",
        ("ScreenMatchMode", "0") => "匹配宽度或高度",
        ("ScreenMatchMode", "1") => "扩展",
        ("ScreenMatchMode", "2") => "收缩",
        _ => value,
    }
}

fn checkbox(enabled: bool) -> Div {
    div()
        .size(px(16.))
        .rounded(px(3.))
        .border_1()
        .border_color(rgb(if enabled { BLUE } else { MUTED }))
        .bg(rgb(if enabled { BLUE } else { BLACK }))
        .when(enabled, |b| b.child(icon("check", BLACK, 14.)))
}
fn section(
    symbol: &str,
    title: &str,
    slot: usize,
    folded: bool,
    enabled: Option<bool>,
    cx: &mut Context<Studio>,
) -> Div {
    row()
        .flex_none()
        .h(px(30.))
        .px_1()
        .mt_1()
        .bg(rgb(HEAD))
        .border_y_1()
        .border_color(rgb(EDGE))
        .child(row().flex_1().min_w_0().h_full().gap_1().cursor_pointer()
            .child(icon(if folded { "right" } else { "down" }, SOFT, 14.))
            .child(icon(symbol, BLUE, 15.))
            .when_some(enabled, |bar, checked| bar.child(checkbox(checked)
                .on_mouse_down(MouseButton::Left, cx.listener(move |s, _, _, cx| {
                    cx.stop_propagation();
                    if !s.session.playing && !s.session.busy && !s.loading && !s.saving {
                        s.request(json!({"op":"property","id":s.doc.id,"index":slot-2,"name":"Enabled","value":!checked}));
                    }
                }))))
            .child(label(title, TEXT).font_weight(FontWeight::SEMIBOLD).flex_1().truncate())
            .on_mouse_down(MouseButton::Left, cx.listener(move |s, _, _, cx| {
                if !s.session.folded.insert(slot) {
                    s.session.folded.remove(&slot);
                }
                if matches!(s.session.text.as_ref().map(|t|t.field),Some(Field::Property(i,_)) if i+2 == slot) {
                    s.session.text = None;
                }
                if slot == 0 { s.entry = None; }
                cx.notify();
            })))
}

fn heading(symbol: &str, title: &str) -> Div {
    row()
        .gap(px(6.))
        .font_weight(FontWeight::SEMIBOLD)
        .child(icon(symbol, SOFT, 15.))
        .child(label(title, TEXT))
}

fn tab(
    symbol: &'static str,
    title: &'static str,
    action: Action,
    active: bool,
    cx: &mut Context<Studio>,
) -> AnyElement {
    row()
        .id((
            "tab",
            match action {
                Action::View(false) => 0usize,
                Action::View(true) => 1,
                Action::Bottom(false) => 2,
                Action::Profiler => 4,
                _ => 3,
            },
        ))
        .h_full()
        .gap(px(6.))
        .px(px(11.))
        .cursor_pointer()
        .border_t_2()
        .border_color(rgb(if active { ACTIVE } else { EDGE }))
        .when(active, |b| b.bg(rgb(PANEL)))
        .hover(|b| b.bg(rgb(HEAD)))
        .child(icon(symbol, if active { TEXT } else { SOFT }, 15.))
        .child(label(title, if active { TEXT } else { SOFT }))
        .on_click(cx.listener(move |s, _, w, cx| s.act(action, w, cx)))
        .into_any_element()
}

struct Hint(&'static str);

#[derive(Clone)]
struct AssetDrag(PathBuf);

impl Render for AssetDrag {
    fn render(&mut self, _: &mut Window, _: &mut Context<Self>) -> impl IntoElement {
        let name = self.0.file_name().unwrap_or_default().to_string_lossy();
        label(name, TEXT)
            .font_family("Microsoft YaHei UI")
            .text_size(px(12.))
            .px_2()
            .py_1()
            .bg(rgb(BLACK))
            .rounded(px(3.))
            .border_1()
            .border_color(rgb(BLUE))
    }
}

impl Studio {
    fn drop_asset(&mut self, drag: &AssetDrag, target: usize, cx: &mut Context<Self>) {
        cx.stop_propagation();
        if self.loading
            || self.saving
            || self.session.busy
            || self.session.playing
            || target >= self.doc.nodes.len()
            || asset_menu::apply_label(&drag.0).is_none()
        {
            return;
        }
        self.select(target);
        self.apply_asset(&drag.0);
        cx.notify();
    }
}

struct FieldHint(String);
impl Render for FieldHint {
    fn render(&mut self, _: &mut Window, _: &mut Context<Self>) -> impl IntoElement {
        div()
            .max_w(px(310.))
            .text_color(rgb(TEXT))
            .font_family("Microsoft YaHei UI")
            .text_size(px(12.))
            .px_3()
            .py_2()
            .rounded(px(4.))
            .bg(rgb(BLACK))
            .border_1()
            .border_color(rgb(HOVER))
            .child(self.0.clone())
    }
}

fn slider_track(
    component: usize,
    field: usize,
    fraction: f32,
    active: bool,
    verify: bool,
    cx: &mut Context<Studio>,
) -> Div {
    let geometry = std::rc::Rc::new(std::cell::Cell::new(None));
    let measure = geometry.clone();
    let probe = verify.then(|| cx.weak_entity());
    let track = div()
        .relative()
        .flex_1()
        .h(px(4.))
        .rounded_full()
        .bg(rgb(BLACK))
        .child(
            div()
                .h_full()
                .w(gpui::relative(fraction))
                .rounded_full()
                .bg(rgb(ACTIVE)),
        )
        .child(
            div()
                .absolute()
                .left(gpui::relative(fraction))
                .ml(px(-5.))
                .top(px(-4.))
                .w(px(10.))
                .h(px(12.))
                .rounded(px(3.))
                .border_1()
                .border_color(rgb(EDGE))
                .bg(rgb(if active { ACTIVE } else { TEXT })),
        )
        .child(
            canvas(
                |_, _, _| (),
                move |bounds, _, window, _| {
                    measure.set(Some(bounds));
                    if let Some(entity) = probe {
                        checks::drag_slider(entity, bounds, window);
                    }
                },
            )
            .absolute()
            .inset_0(),
        );
    row()
        .flex_1()
        .min_w_0()
        .h_full()
        .px(px(6.))
        .mr_1()
        .cursor(CursorStyle::ResizeLeftRight)
        .child(track)
        .on_mouse_down(
            MouseButton::Left,
            cx.listener(move |studio, event: &MouseDownEvent, _, cx| {
                if studio.loading || studio.saving || studio.session.busy || studio.session.playing
                {
                    return;
                }
                let Some(bounds) = geometry.get() else {
                    return;
                };
                studio.entry = None;
                studio.session.text = None;
                studio.session.slider = Some(slider::Drag {
                    object: studio.doc.id,
                    component,
                    field,
                    pointer: event.position.x,
                    left: bounds.origin.x,
                    width: bounds.size.width,
                });
                cx.stop_propagation();
                cx.notify();
            }),
        )
}

impl Render for Hint {
    fn render(&mut self, _: &mut Window, _: &mut Context<Self>) -> impl IntoElement {
        label(self.0, TEXT)
            .font_family("Microsoft YaHei UI")
            .text_size(px(12.))
            .px_2()
            .py_1()
            .bg(rgb(BLACK))
            .rounded(px(3.))
            .border_1()
            .border_color(rgb(HOVER))
    }
}

fn hint(action: Action, default: &'static str, active: bool) -> &'static str {
    match action {
        Action::Play if active => "停止    Ctrl+P",
        Action::Play => "运行    Ctrl+P",
        Action::Pause => "暂停或继续    Ctrl+Shift+P",
        Action::Step => "前进一帧    Ctrl+Alt+P",
        Action::Reload => "重新运行",
        Action::Tool(Tool::Pan) => "平移视口    Q",
        Action::Tool(Tool::Move) => "移动    W",
        Action::Tool(Tool::Rotate) => "旋转    E",
        Action::Tool(Tool::Scale) => "缩放    R",
        Action::Axis(_) => "沿指定轴拖动，再次点击解除锁定",
        Action::Undo => "撤销    Ctrl+Z",
        Action::Redo => "重做    Ctrl+Y",
        Action::Open => "打开场景或项目    Ctrl+O",
        Action::Hub => "打开项目中心，保留当前编辑窗口",
        Action::Save => "保存    Ctrl+S",
        Action::Import => "导入 OBJ、GLB 或 glTF",
        Action::Remove(_) => "移除组件",
        Action::Focus => "聚焦对象    F",
        Action::Home => "返回主摄像机    Home",
        Action::Snap => "增量吸附    拖动时按住 Ctrl",
        Action::Expand => "最大化或还原视口    Shift+Space",
        Action::Grid => "显示网格    G",
        Action::Wire => "切换线框",
        Action::Projection => "切换透视与正交投影",
        Action::PlaneView => "切换到 XY 平面编辑，再次单击还原视角",
        Action::Live => "持续刷新着色效果与帧率",
        Action::Refresh => "刷新资源    Ctrl+R",
        Action::Menu(Menu::Context) => "对象操作",
        Action::Menu(Menu::Create) => "创建游戏对象",
        Action::Menu(Menu::Assets) => "在当前项目目录创建脚本、预制体或文件夹",
        Action::Menu(Menu::Projects) => "新建或打开项目，以使用 Assets 目录",
        Action::RevealAsset => "在资源管理器中定位所选资源",
        Action::Diagnose => "检查所有 C# 脚本，不运行代码    F6",
        Action::OpenSource => "在 C# 工程中打开脚本并定位到出错行",
        Action::ApplyPrefab => "将当前对象及子层级覆盖写入关联预制体",
        Action::RevertPrefab => "从磁盘还原实例，保留根节点名称、启用状态和变换",
        Action::KeepTransforms(true) => "将所选对象的运行时局部位置复制到编辑场景，停止后可撤销",
        Action::KeepTransforms(false) => "取回当前局部位置、旋转和缩放，停止后可撤销",
        _ => default,
    }
}

fn button(
    symbol: &'static str,
    text: &'static str,
    action: Action,
    active: bool,
    cx: &mut Context<Studio>,
) -> AnyElement {
    // When the popup is visible, pressing either trigger already dismisses it.
    let dismisses_picker = active && matches!(action, Action::Menu(Menu::Components));
    row()
        .id((symbol, action_id(action)))
        .when(!dismisses_picker, |b| {
            b.tooltip(move |_, cx| cx.new(|_| Hint(hint(action, text, active))).into())
                .on_click(cx.listener(move |s, _, w, cx| s.act(action, w, cx)))
        })
        .gap(px(5.))
        .h(px(26.))
        .px(px(if text.is_empty() { 8. } else { 9. }))
        .rounded(px(3.))
        .cursor_pointer()
        .flex_none()
        .when(active, |b| b.bg(rgb(CURRENT)))
        .hover(|b| b.bg(rgb(HOVER)))
        .when(!symbol.is_empty(), |b| {
            b.child(icon(symbol, if active { 0xa6d2ff } else { TEXT }, 15.))
        })
        .when(!text.is_empty(), |b| b.child(label(text, TEXT)))
        .into_any_element()
}

fn action_id(action: Action) -> usize {
    match action {
        Action::Menu(menu) => menu as usize + 60,
        Action::Axis(axis) => axis + 20,
        Action::Reload => 30,
        Action::Reset => 31,
        Action::Refresh => 32,
        Action::RevealAsset => 39,
        Action::ApplyPrefab => 40,
        Action::RevertPrefab => 41,
        Action::Diagnose => 42,
        Action::OpenSource => 43,
        Action::RevealSource => 44,
        Action::Profiler => 45,
        Action::KeepTransforms(true) => 46,
        Action::KeepTransforms(false) => 47,
        Action::Hub => 48,
        Action::ApplyAsset => 49,
        Action::PlaneView => 50,
        Action::Remove(index) => 100 + index,
        _ => 0,
    }
}

fn divider() -> Div {
    div()
        .w(px(1.))
        .h(px(18.))
        .flex_none()
        .mx(px(5.))
        .bg(rgb(EDGE))
}

impl Studio {
    fn header(&self, cx: &mut Context<Self>) -> Div {
        let s = &self.session;
        let mut menu = row()
            .h(px(29.))
            .flex_none()
            .px_2()
            .bg(rgb(0x222428))
            .child(logo(19.))
            .child(
                label("淬光", TEXT)
                    .ml_1()
                    .mr_3()
                    .font_weight(FontWeight::BOLD)
                    .text_size(px(14.)),
            );
        for (caption, id) in [
            ("文件", Menu::File),
            ("编辑", Menu::Edit),
            ("资源", self.asset_menu()),
            ("游戏对象", Menu::Create),
            ("组件", Menu::Components),
            ("窗口", Menu::Window),
            ("帮助", Menu::Help),
        ] {
            let active = matches!(id, Menu::Components) && self.editing(Field::Component);
            menu = menu.child(button("", caption, Action::Menu(id), active, cx));
        }
        menu = menu
            .child(div().flex_1())
            .child(icon("layers", MUTED, 14.))
            .child(
                label(
                    format!(
                        "  {}{}",
                        self.doc.name,
                        if self.doc.dirty() { "  *" } else { "" }
                    ),
                    SOFT,
                )
                .truncate()
                .max_w(px(260.)),
            )
            .child(div().flex_1());
        menu = menu.child(button("history", "项目中心", Action::Hub, false, cx));
        if self.classic.is_some() {
            menu = menu.child(divider()).child(button(
                "classic",
                "完整编辑器",
                Action::Classic,
                false,
                cx,
            ));
        }
        let mut tools = row().flex_1().gap(px(1.));
        for (tool, symbol) in [
            (Tool::Pan, "hand"),
            (Tool::Move, "move"),
            (Tool::Rotate, "rotate"),
            (Tool::Scale, "scale"),
        ] {
            tools = tools.child(button(symbol, "", Action::Tool(tool), s.tool == tool, cx));
        }
        tools = tools.child(divider());
        for i in 0..3 {
            tools = tools.child(button(
                "",
                ["X", "Y", "Z"][i],
                Action::Axis(i),
                s.axis == Some(i),
                cx,
            ));
        }
        tools = tools
            .child(divider())
            .child(button("snap", "吸附", Action::Snap, s.snap, cx));
        let play = row()
            .rounded(px(4.))
            .border_1()
            .border_color(rgb(EDGE))
            .bg(rgb(PANEL))
            .gap(px(1.))
            .child(button(
                if s.playing { "stop" } else { "play" },
                "",
                Action::Play,
                s.playing,
                cx,
            ))
            .child(
                row()
                    .when(!s.playing, |b| b.opacity(0.42))
                    .child(button("pause", "", Action::Pause, s.paused, cx))
                    .child(button("step", "", Action::Step, false, cx))
                    .child(button("reset", "", Action::Reload, false, cx)),
            );
        let files = row()
            .flex_1()
            .justify_end()
            .child(div().when(!self.doc.undo, |b| b.opacity(0.4)).child(button(
                "undo",
                "",
                Action::Undo,
                false,
                cx,
            )))
            .child(div().when(!self.doc.redo, |b| b.opacity(0.4)).child(button(
                "redo",
                "",
                Action::Redo,
                false,
                cx,
            )))
            .child(divider())
            .child(button("open", "打开", Action::Open, false, cx))
            .child(button("save", "保存", Action::Save, false, cx))
            .child(button("plus", "导入", Action::Import, false, cx));
        column().flex_none().child(menu).child(
            row()
                .h(px(38.))
                .px_2()
                .bg(rgb(if s.playing { 0x24364b } else { HEAD }))
                .border_b_1()
                .border_color(rgb(EDGE))
                .child(tools)
                .child(play)
                .child(files),
        )
    }
    fn search(&self, project: bool, cx: &mut Context<Self>) -> Div {
        let (field, value, hint) = if project {
            (Field::Asset, &self.session.assets.filter, "搜索资源")
        } else {
            (Field::Search, &self.doc.filter, "搜索名称或组件")
        };
        let active = self.editing(field);
        row()
            .h(px(23.))
            .gap_1()
            .px_1()
            .flex_1()
            .min_w_0()
            .bg(rgb(BLACK))
            .border_1()
            .border_color(rgb(if active { ACTIVE } else { EDGE }))
            .rounded(px(4.))
            .cursor_text()
            .child(icon("search", MUTED, 14.))
            .child(if active {
                self.editor_field(cx)
            } else if value.is_empty() {
                label(hint, MUTED).flex_1().truncate()
            } else {
                label(value, TEXT).flex_1().truncate()
            })
            .when(!value.is_empty(), |b| {
                b.child(
                    row()
                        .cursor_pointer()
                        .child(icon("close", SOFT, 14.))
                        .on_mouse_down(
                            MouseButton::Left,
                            cx.listener(move |s, _, _, cx| {
                                cx.stop_propagation();
                                s.session.text = None;
                                if project {
                                    s.session.assets.filter.clear();
                                } else {
                                    s.doc.set_filter(String::new());
                                    s.reveal();
                                }
                                cx.notify();
                            }),
                        ),
                )
            })
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(move |s, _, _, cx| {
                    let value = if project {
                        s.session.assets.filter.clone()
                    } else {
                        s.doc.filter.clone()
                    };
                    s.begin_text(field, value);
                    cx.notify();
                }),
            )
    }
    fn hierarchy(&self, cx: &mut Context<Self>) -> Div {
        let count = self.doc.rows().len();
        column().w(px(self.session.left)).flex_none().bg(rgb(PANEL))
            .child(row().h(px(30.)).px_3().bg(rgb(HEAD)).flex_none()
                .child(heading("layers","层级")).child(label(count.to_string(),MUTED).ml_2()))
            .child(row().p_1().pr_2().gap_1().flex_none()
                .child(button("plus","▾",Action::Menu(Menu::Create),false,cx))
                .child(self.search(false,cx)))
            .child(row().h(px(25.)).bg(rgb(0x303338)).flex_none().px_2().gap(px(6.))
                .on_mouse_down(MouseButton::Right,cx.listener(|s,_,w,cx|s.object_context(None,w,cx)))
                .child(icon("layers",SOFT,14.)).child(label(&self.doc.name,TEXT).truncate().font_weight(FontWeight::SEMIBOLD))
                .when(self.doc.dirty,|b|b.child(label("*",GOLD))))
            .child(div().flex_1().min_h_0().overflow_hidden()
                    .on_mouse_down(MouseButton::Right,cx.listener(|s,_,w,cx|s.object_context(None,w,cx)))
                    .child(gpui::uniform_list(
                            "tree",
                            count,
                            cx.processor(|studio, range: std::ops::Range<usize>, _, cx| {
                                if let Some(check) = studio.check.as_mut() {
                                    check.peak_rows = check.peak_rows.max(range.len());
                                }
                                studio.doc.rows()[range]
                                    .iter()
                                    .map(|&(index, depth, children)| {
                                        let node = &studio.doc.nodes[index];
                                        let selected = index == studio.doc.id || studio.doc.group.contains(&index);
                                        let fg = if selected {
                                            0xffffff
                                        } else if !node.state.enabled {
                                            MUTED
                                        } else {
                                            TEXT
                                        };
                                        let symbol = if studio.doc.is_collapsed(index) {
                                            "right"
                                        } else {
                                            "down"
                                        };
                                        row()
                                            .id(("node", index))
                                            .w_full()
                                            .h(px(24.))

                                            .pl(px(3. + depth.min(5) as f32 * 14.))
                                            .pr_2()
                                            .when(selected, |b| b.bg(rgb(CURRENT)))
                                            .when(!selected, |b| b.hover(|b| b.bg(rgb(HOVER))))
                                            .drag_over::<AssetDrag>(|b, _, _, _| b.bg(rgb(CURRENT)))
                                            .on_drop(cx.listener(move |s, asset: &AssetDrag, _, cx| {
                                                s.drop_asset(asset, index, cx);
                                            }))
                                            .cursor_pointer()
                                            .child(row().w(px(18.)).h_full().flex_none().when(
                                                children,
                                                |b| {
                                                    b.child(icon(symbol, SOFT, 13.)).on_mouse_down(
                                                        MouseButton::Left,
                                                        cx.listener(move |s, _, _, cx| {
                                                            cx.stop_propagation();
                                                            s.doc.toggle_branch(index);
                                                            cx.notify();
                                                        }),
                                                    )
                                                },
                                            ))
                                            .child(icon(
                                                node_icon(node),
                                                if node.prefab.is_some() {BLUE} else if selected || node.source == "light" {
                                                    GOLD
                                                } else {
                                                    SOFT
                                                },
                                                15.,
                                            ))
                                            .child(if index == studio.doc.id && studio.editing(Field::RenameInTree) {
                                                studio.editor_field(cx).ml_1()
                                            } else { label(&node.name, fg).ml_2().flex_1().truncate() })
                                            .child(row().id(("visible",index)).size(px(19.)).justify_center().hover(|b|b.bg(rgb(BLACK)))
                                                .child(icon(if node.state.enabled{"eye"}else{"hide"},if node.state.enabled{MUTED}else{RED},13.))
                                                .on_mouse_down(MouseButton::Left,cx.listener(move|s,_,w,cx|{
                                                    cx.stop_propagation();if !s.doc.group.contains(&index){s.select(index);} s.act(Action::Enabled,w,cx);
                                                })))
                                            .on_mouse_down(MouseButton::Right,cx.listener(move|s,_,w,cx|{
                                                cx.stop_propagation();
                                                s.object_context(Some(index),w,cx);
                                            }))
                                            .on_mouse_up(MouseButton::Left,cx.listener(move|s,e:&gpui::MouseUpEvent,_,cx|{
                                                if let Some((child,p))=s.session.hierarchy_drag.take(){
                                                    if child==index {
                                                        s.select(index);
                                                    }else if !s.session.playing && !s.session.busy && !s.loading && f32::from(e.position.y-p.y).abs()>4.{
                                                        let ids=if s.doc.group.contains(&child){s.doc.ids()}else{vec![child]};
                                                        s.request(json!({"op":"reparent","id":child,"ids":ids,"parent":index}));
                                                    }
                                                    cx.notify();
                                                }
                                            }))
                                            .on_mouse_down(
                                                MouseButton::Left,
                                                cx.listener(
                                                    move |s, event: &MouseDownEvent, w, cx| {
                                                        // Keep the Inspector target until release when wiring a reference.
                                                        if event.modifiers.control||event.modifiers.shift||event.click_count>1{
                                                            s.choose_nodes(index,event.modifiers.control,event.modifiers.shift);
                                                        }else{s.session.hierarchy_drag=Some((index,event.position));}
                                                        if event.click_count == 2 {
                                                            s.act(Action::Focus, w, cx);
                                                        }
                                                        cx.notify();
                                                    },
                                                ),
                                            )
                                    })
                                    .collect::<Vec<_>>()
                            }),
                        )
                        .size_full()
                        .track_scroll(&self.tree),
                    ),
            )
    }

    fn transform_axis(&self, axis: usize, cx: &mut Context<Self>) -> impl IntoElement + use<> {
        let col = axis % 3;
        let editing = self.entry.as_ref().filter(|(i, _)| *i == axis);
        let value = editing
            .map(|(_, text)| format!("{text}|"))
            .unwrap_or_else(|| {
                let n = self.doc.nodes[self.doc.id].state.values[axis];
                // World canvases often use sub-centimetre scale factors.
                if n != 0. && n.abs() < 0.01 {
                    n.to_string()
                } else {
                    format!("{n:.2}")
                }
            });
        let selected = editing.is_some() || self.scrub.as_ref().is_some_and(|s| s.axis == axis);
        row()
            .id(("number", axis))
            .flex_1()
            .min_w_0()
            .h(px(23.))
            .px(px(4.))
            .gap_1()
            .rounded(px(3.))
            .bg(rgb(BLACK))
            .border_1()
            .border_color(rgb(if selected { ACTIVE } else { EDGE }))
            .hover(|b| b.border_color(rgb(SOFT)))
            .cursor(CursorStyle::ResizeLeftRight)
            .child(label(["X", "Y", "Z"][col], [RED, GREEN, BLUE][col]).text_size(px(11.)))
            .child(
                label(value, TEXT)
                    .font_family("Segoe UI")
                    .text_size(px(12.))
                    .truncate(),
            )
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(move |s, e: &MouseDownEvent, _, cx| {
                    if s.loading || s.session.playing || s.session.busy || s.saving {
                        return;
                    }
                    s.session.text = None;
                    s.entry = None;
                    s.scrub = Some(Scrub {
                        axis,
                        before: s.doc.nodes[s.doc.id].state,
                        start: e.position.x.into(),
                        changed: false,
                    });
                    cx.notify();
                }),
            )
    }

    fn inspector(&self, media: Option<&project::Entry>, cx: &mut Context<Self>) -> Div {
        let panel = column()
            .w(px(self.session.right))
            .flex_none()
            .bg(rgb(PANEL))
            .child(
                row()
                    .h(px(34.))
                    .px_3()
                    .bg(rgb(HEAD))
                    .flex_none()
                    .child(heading("props", "检视面板"))
                    .when(media.is_none() && !self.doc.group.is_empty(), |b| {
                        b.child(label(format!("   已选 {} 项", self.doc.group.len()), BLUE))
                    })
                    .child(div().flex_1())
                    .when(media.is_none() && self.session.playing, |b| {
                        b.child(label("运行中 · 编辑场景", BLUE))
                    })
                    .when(media.is_some(), |b| {
                        b.child(
                            row()
                                .id("close-media")
                                .cursor_pointer()
                                .p_1()
                                .rounded(px(3.))
                                .hover(|b| b.bg(rgb(HOVER)))
                                .child(icon("close", TEXT, 16.))
                                .on_click(cx.listener(|s, _, _, cx| {
                                    s.dismiss_media();
                                    cx.notify();
                                })),
                        )
                    }),
            );
        if let Some(file) = media {
            let surface = self.viewport.clone();
            let path = file.path.clone();
            return panel.child(
                canvas(
                    |_, _, _| (),
                    move |bounds, _, window, _| {
                        surface.arrange_preview(&path, bounds, window.scale_factor())
                    },
                )
                .w_full()
                .flex_1(),
            );
        }
        let Some(node) = self.doc.nodes.get(self.doc.id) else {
            return panel;
        };
        let enabled = node.state.enabled;
        // Nested canvases inherit their root's render mode and use the normal anchored controls.
        let ui = node.meshes == 0
            && node
                .components
                .iter()
                .any(|c| c == "RectTransformComponent");
        let root_mode = node
            .properties
            .iter()
            .find(|c| c.name == "CanvasComponent")
            .and_then(|c| c.fields.iter().find(|p| p.name == "RenderMode"))
            .and_then(|p| p.value.as_str());
        let show_transform = !ui || root_mode == Some("WorldSpace");
        let hide_transform = self.session.folded.contains(&0);
        let mut content = column()
            .flex_none()
            .gap(px(4.))
            .pb_4()
            .child(
                row()
                    .gap_2()
                    .p_3()
                    .child(icon(node_icon(node), BLUE, 24.))
                    .child(
                        row()
                            .id("enabled")
                            .cursor_pointer()
                            .child(checkbox(enabled))
                            .on_click(cx.listener(|s, _, w, cx| s.act(Action::Enabled, w, cx))),
                    )
                    .child(
                        row()
                            .flex_1()
                            .min_w_0()
                            .h(px(25.))
                            .bg(rgb(BLACK))
                            .rounded(px(3.))
                            .px_1()
                            .border_1()
                            .border_color(rgb(if self.editing(Field::Rename) {
                                ACTIVE
                            } else {
                                EDGE
                            }))
                            .cursor_text()
                            .child(if self.editing(Field::Rename) {
                                self.editor_field(cx)
                            } else {
                                label(&node.name, TEXT).truncate()
                            })
                            .on_mouse_down(
                                MouseButton::Left,
                                cx.listener(|s, _, w, cx| s.act(Action::InspectorRename, w, cx)),
                            ),
                    )
                    .child(button("more", "", Action::Menu(Menu::Context), false, cx)),
            )
            .when(self.session.playing, |b| {
                b.child(
                    row()
                        .px_3()
                        .gap_1()
                        .pb_1()
                        .child(label("运行快照", BLUE).flex_1())
                        .child(button(
                            "",
                            "保留位置",
                            Action::KeepTransforms(true),
                            false,
                            cx,
                        ))
                        .child(button(
                            "",
                            "保留变换",
                            Action::KeepTransforms(false),
                            false,
                            cx,
                        )),
                )
            })
            .when(!self.doc.group.is_empty() && !self.session.playing, |b| {
                b.child(
                    column()
                        .px_3()
                        .gap_1()
                        .child(
                            label("批量操作   启用、复制、删除、重置与内置组件", BLUE)
                                .text_size(px(11.))
                                .truncate(),
                        )
                        .child(label("数值与属性仅编辑当前对象", MUTED).text_size(px(11.))),
                )
            })
            .when_some(
                node.prefab
                    .as_ref()
                    .filter(|_| self.doc.group.is_empty() && !self.session.playing),
                |b, path| {
                    b.child(
                        row()
                            .px_3()
                            .gap_1()
                            .pb_1()
                            .child(icon("cube", BLUE, 15.))
                            .child(
                                label(path.file_name().unwrap_or_default().to_string_lossy(), BLUE)
                                    .flex_1()
                                    .truncate(),
                            )
                            .child(button("", "应用", Action::ApplyPrefab, false, cx))
                            .child(button("", "还原", Action::RevertPrefab, false, cx)),
                    )
                },
            )
            .when(show_transform, |b| {
                b.child(
                    section("move", "变换  Transform", 0, hide_transform, None, cx).child(button(
                        "reset",
                        "重置",
                        Action::Reset,
                        false,
                        cx,
                    )),
                )
            });
        let transforms: &[&str] = if hide_transform || !show_transform {
            &[]
        } else {
            &["位置", "旋转", "缩放"]
        };
        for (r, title) in transforms.iter().enumerate() {
            let mut values = row()
                .w_full()
                .px_3()
                .gap_1()
                .child(label(*title, SOFT).w(px(34.)).text_size(px(12.)));
            for col in 0..3 {
                values = values.child(self.transform_axis(3 * r + col, cx));
            }
            content = content.child(values);
        }

        if node.meshes > 0 {
            let folded = self.session.folded.contains(&1);
            content = content
                .child(section("cube", "网格  Mesh", 1, folded, None, cx))
                .when(!folded, |b| {
                    b.child(
                        row()
                            .gap_3()
                            .px_3()
                            .h(px(25.))
                            .child(label("网格", SOFT))
                            .child(label(node.meshes.to_string(), TEXT))
                            .child(divider())
                            .child(label("三角形", SOFT))
                            .child(label(node.triangles.to_string(), TEXT)),
                    )
                });
        }
        for (i, component) in node.components.iter().enumerate() {
            let name = if component == "ScriptComponent" {
                node.properties
                    .get(i)
                    .map(|info| info.name.as_str())
                    .filter(|name| !name.is_empty())
                    .unwrap_or("Script")
            } else {
                component.trim_end_matches("Component")
            };
            let symbol = if name.contains("Light") {
                "light"
            } else if name.contains("Camera") {
                "camera"
            } else if name.contains("Collider") {
                "wire"
            } else if name == "RectTransform" || name == "Canvas" {
                "grid"
            } else if ui {
                "image"
            } else {
                "script"
            };
            let enabled = node
                .properties
                .get(i)
                .and_then(|info| info.fields.iter().find(|p| p.name == "Enabled"))
                .map(|p| {
                    p.value.as_bool().unwrap_or_else(|| {
                        p.value
                            .as_str()
                            .is_some_and(|s| s.eq_ignore_ascii_case("true"))
                    })
                });
            let folded = self.session.folded.contains(&(i + 2));
            let heading = match component.as_str() {
                "CanvasComponent" => "画布  Canvas",
                "RectTransformComponent" => "矩形变换  RectTransform",
                "TextComponent" => "文字  Text",
                _ => name,
            };
            content = content.child(
                section(symbol, heading, i + 2, folded, enabled, cx).child(button(
                    "trash",
                    "",
                    Action::Remove(i),
                    false,
                    cx,
                )),
            );
            if folded {
                continue;
            }
            if component == "CanvasComponent" && root_mode.is_none() {
                content =
                    content.child(label("渲染模式跟随根画布", MUTED).px_3().text_size(px(11.)));
            }
            if component == "VideoPlayerComponent" {
                content = content.child(
                    label("LibVLC · 运行后在游戏视口播放", BLUE)
                        .text_size(px(11.))
                        .px_3()
                        .my_1(),
                );
            }
            if let Some(info) = node.properties.get(i) {
                if component == "RectTransformComponent" {
                    content = content.child(self.rect_transform(i, info, ui, root_mode, cx));
                    continue;
                }
                for (j, prop) in info.fields.iter().enumerate() {
                    if prop.name == "Enabled" {
                        continue;
                    }
                    if let Some(title) = prop.header.as_ref() {
                        content = content.child(
                            row()
                                .flex_none()
                                .mx_3()
                                .mt_1()
                                .h(px(24.))
                                .gap_2()
                                .child(
                                    label(title, BLUE)
                                        .font_weight(FontWeight::SEMIBOLD)
                                        .truncate(),
                                )
                                .child(div().flex_1().h(px(1.)).bg(rgb(HOVER))),
                        );
                    }
                    let field = Field::Property(i, j);
                    let limits = prop.range.filter(slider::Limits::valid);
                    let drag =
                        self.session.slider.as_ref().filter(|d| {
                            d.object == self.doc.id && d.component == i && d.field == j
                        });
                    let text = drag
                        .and_then(|d| d.preview(prop))
                        .or_else(|| prop.value.as_str().map(str::to_owned))
                        .unwrap_or_else(|| prop.value.to_string());
                    let editable = self.editing(field);
                    let boolean = prop.kind.eq_ignore_ascii_case("bool") || prop.kind == "Boolean";
                    let checked = text.eq_ignore_ascii_case("true");
                    let options = prop.options.clone();
                    let labels = prop.option_labels.clone();
                    let system_font = prop.kind == "font:system";
                    let multiline = prop.kind == "uiText";
                    let swatch = text
                        .strip_prefix('#')
                        .filter(|hex| {
                            prop.caption.is_some()
                                && prop.name.ends_with("Color")
                                && matches!(hex.len(), 6 | 8)
                        })
                        .and_then(|hex| u32::from_str_radix(hex, 16).ok())
                        .map(|ink| ink & 0xffffff);
                    let enum_field = options.is_some()
                        || prop.kind.starts_with("ref:")
                        || prop.kind.starts_with("asset:");
                    let canvas = component == "CanvasComponent";
                    let caption = if canvas {
                        canvas_field(&prop.name)
                    } else {
                        prop.caption.as_deref().unwrap_or(&prop.name)
                    };
                    let value = if boolean {
                        checkbox(checked)
                    } else if editable {
                        self.editor_field(cx)
                    } else if multiline {
                        div()
                            .flex_1()
                            .min_w_0()
                            .overflow_hidden()
                            .text_color(rgb(TEXT))
                            .child(text.clone())
                    } else {
                        label(
                            if canvas {
                                canvas_choice(&prop.name, &text)
                            } else if let Some(titles) = &labels
                                && let Some(index) = options
                                    .as_ref()
                                    .and_then(|items| items.iter().position(|item| item == &text))
                            {
                                titles.get(index).unwrap_or(&text)
                            } else {
                                &text
                            },
                            TEXT,
                        )
                        .truncate()
                        .flex_1()
                    };
                    let mut details = prop.name.clone();
                    let reference = prop.kind.starts_with("ref:");
                    if reference {
                        details.push_str("\n将层级对象拖到这里，或单击选择引用");
                    }
                    if let Some(hint) = &prop.tooltip {
                        details.push('\n');
                        details.push_str(hint);
                    }
                    if let Some(range) = limits {
                        if !details.is_empty() {
                            details.push('\n');
                        }
                        details.push_str(&format!(
                            "范围  {} 至 {}    拖动或输入数值",
                            range.min, range.max
                        ));
                    }
                    let label_width =
                        self.session.right * if limits.is_some() { 0.34 } else { 0.43 };
                    content=content.child(row().id(("field",(i<<32)|j)).px_3().gap_1().h(px(if multiline {74.} else {23.})).flex_none()
                        .when(!details.is_empty() && drag.is_none() && !editable, |b|b.tooltip(move|_,cx|cx.new(|_|FieldHint(details.clone())).into()))
                        .child(label(caption,SOFT).w(px(label_width)).truncate())
                        .when_some(limits,|b,range|b.child(slider_track(i,j,range.fraction(&text),drag.is_some(),
                            self.check.as_ref().is_some_and(|test|test.stage==70) && prop.name=="speed" && info.name=="StudioProbe",cx)))
                        .child(row().min_w_0().h_full().when(multiline,|b|b.overflow_hidden())
                            .when(limits.is_some(),|b|b.w(px(62.)).flex_none())
                            .when(limits.is_none(),|b|b.flex_1())
                            .when(!boolean,|b|b.bg(rgb(BLACK)).border_1().border_color(rgb(if editable{ACTIVE}else{EDGE})).rounded(px(3.)).px_1())
                            .when_some(swatch,|b,color|b.child(div().size(px(13.)).mr_1().rounded(px(2.)).bg(rgb(color))))
                            .cursor_pointer().child(value)
                            .when(enum_field,|b|b.child(icon("down",SOFT,13.)))
                            .when(system_font,|b|b.child(
                                row().id(("font-pick",(i<<32)|j)).p_1().hover(|b|b.bg(rgb(HOVER))).child(icon("down",SOFT,13.))
                                    .on_mouse_down(MouseButton::Left,cx.listener(move|s,_,window,cx|{
                                        cx.stop_propagation();
                                        if s.session.playing || s.session.busy || s.loading || s.saving { return; }
                                        s.entry=None;
                                        s.session.text=None;
                                        let prop=&s.doc.nodes[s.doc.id].properties[i].fields[j];
                                        if let Some(items)=s.doc.references.get(&prop.kind) {
                                            let titles=items.iter().map(|name|name.replace('&',"&&")).collect::<Vec<_>>();
                                            if let Some(choice)=commands::choose(titles.iter().map(String::as_str),window)
                                                && let Some(selected)=items.get(choice) {
                                                s.request(json!({"op":"property","id":s.doc.id,"index":i,"name":prop.name,"value":selected}));
                                            }
                                        }
                                        cx.notify();
                                    }))
                            ))
                            .when(reference,|b|b
                                .when(self.session.hierarchy_drag.is_some(),|b|b.border_color(rgb(BLUE)))
                                .on_mouse_up(MouseButton::Left,cx.listener(move|s,_,w,cx|{
                                    if let Some((source,_))=s.session.hierarchy_drag.take(){
                                        s.drop_reference(source,i,j,w);
                                        cx.notify();
                                    }
                                })))
                            .on_mouse_down(MouseButton::Left,cx.listener(move|s,_,window,cx|{
                                if s.session.playing||s.session.busy||s.loading||s.saving{return;}
                                s.entry=None;
                                let name=s.doc.nodes[s.doc.id].properties[i].fields[j].name.clone();
                                s.session.text=None;
                                let reference=&s.doc.nodes[s.doc.id].properties[i].fields[j].kind;
                                if system_font {
                                    s.begin_text(field,text.clone());
                                }else if let Some(items)=options.as_ref().or_else(||s.doc.references.get(reference)){
                                    let titles=items.iter().enumerate().map(|(k,x)|{
                                        let title = if canvas { canvas_choice(&name,x) } else { labels.as_ref().and_then(|l|l.get(k)).unwrap_or(x) };
                                        title.replace('&',"&&")
                                    }).collect::<Vec<_>>();
                                    if let Some(choice)=commands::choose(titles.iter().map(String::as_str),window)
                                        && let Some(selected)=items.get(choice) && selected!=&text{
                                        s.request(json!({"op":"property","id":s.doc.id,"index":i,"name":name,"value":selected}));
                                    }
                                }else if boolean{
                                    s.request(json!({"op":"property","id":s.doc.id,"index":i,"name":name,"value":if checked{"False"}else{"True"}}));
                                }else{s.begin_text(field,text.clone());}
                                cx.notify();
                            }))));
                }
            }
        }
        let anchor = self.session.component_button.clone();
        let picking = self.editing(Field::Component);
        content = content.child(
            row()
                .justify_center()
                .mt_3()
                .on_children_prepainted(move |buttons, _, _| anchor.set(buttons[0]))
                .child(
                    row()
                        .rounded(px(4.))
                        .border_1()
                        .border_color(rgb(EDGE))
                        .bg(rgb(HOVER))
                        .child(button(
                            "plus",
                            "添加组件",
                            Action::Menu(Menu::Components),
                            picking,
                            cx,
                        )),
                ),
        );
        panel
            .drag_over::<AssetDrag>(|b, _, _, _| b.border_1().border_color(rgb(BLUE)))
            .on_drop(cx.listener(|s, asset: &AssetDrag, _, cx| {
                s.drop_asset(asset, s.doc.id, cx);
            }))
            .child(
                div()
                    .id(("inspector", self.doc.id))
                    .track_scroll(&self.inspector)
                    .flex_1()
                    .min_h_0()
                    .overflow_y_scroll()
                    .child(content),
            )
            .when(picking, |panel| panel.child(self.component_picker(cx)))
    }
}
#[path = "panels.rs"]
mod panels;
