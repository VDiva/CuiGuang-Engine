use super::*;
mod asset_field;
mod color;
mod desk;
mod inspector_tools;
mod component_preset;
mod model_panel;
mod model_import;
mod model_source;
mod model_performance;
pub mod picker;
mod play_edits;
mod rect_transform;
mod sky;
mod toolbar;
mod view_panels;
mod world_panel;
pub(crate) mod director;
use gpui::{
    AnyElement, CursorStyle, Div, FontWeight, Image, ImageFormat, MouseDownEvent, ScrollEvent,
    canvas, div, img, rgb, svg,
};
use std::sync::{Arc, LazyLock};

const BLACK: u32 = 0x141414;
const PANEL: u32 = 0x242424;
const HEAD: u32 = 0x303030;
const EDGE: u32 = 0x101010;
const HOVER: u32 = 0x414141;
const TEXT: u32 = 0xe4e4e4;
const SOFT: u32 = 0xbebebe;
const MUTED: u32 = 0x999999;
const ACTIVE: u32 = 0x2f80d7;
const CURRENT: u32 = 0x205d99;
const GREEN: u32 = 0x6bd98a;
const RED: u32 = 0xf17b78;
const BLUE: u32 = 0x70b5ff;
const GOLD: u32 = 0xf3ba63;

#[derive(Clone, Copy)]
pub(crate) struct ShapeDrag(pub &'static str);

impl Render for ShapeDrag {
    fn render(&mut self, _: &mut Window, _: &mut Context<Self>) -> impl IntoElement {
        row().bg(rgb(CURRENT)).px_2().py_1().rounded_sm()
            .child(icon("plus", TEXT, 14.)).child(label("贴面放置", TEXT))
    }
}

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

pub(crate) fn caption_buttons(maximized: bool) -> Div {
    use gpui::WindowControlArea;
    let mut menu = row().h(px(30.)).flex_none();
    // GPUI forwards the native hit tests to Windows, including double click,
    // snapping and WM_CLOSE. Do not issue a second action on mouse-up.
    for (area, symbol) in [
        (WindowControlArea::Min, "minimize"),
        (WindowControlArea::Max, if maximized { "restore" } else { "maximize" }),
        (WindowControlArea::Close, "close"),
    ] {
        menu = menu.child(row()
            .id(("caption", area as usize))
            .h_full().w(px(45.)).flex_none().justify_center()
            .window_control_area(area)
            .hover(move |b| b.bg(rgb(if area == WindowControlArea::Close { 0xc42b1c } else { HEAD })))
            .child(icon(symbol, TEXT, 15.)));
    }
    menu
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
        "terrain" => "M2 19 9 5l5 8 3-5 5 11ZM6 11l3 1 2-2",
        "foliage" => "M20 3C20 15 17 20 8 18 3 16 3 8 12 7q5-1 8-4ZM3 21l12-10",
        "spline" => "M2 15h5v5H2ZM17 4h5v5h-5ZM7 17.5C13 17.5 10 6.5 17 6.5",
        "raise" => "M2 18q5 0 7-4t6 0 7 4M12 9V2M8 6l4-4 4 4",
        "lower" => "M2 12q5 0 7 4t6 0 7-4M12 2v8M8 6l4 4 4-4",
        "smooth" => "M2 16q6-9 10-4t10-4M2 20q6-9 10-4t10-4",
        "level" => "M2 13h20M12 2v7M9 6l3 3 3-3M4 17h16M6 21h12",
        "snow" => "M12 2v20M3 7l18 10M3 17 21 7M9 4l3 3 3-3M9 20l3-3 3 3",
        "fir" => "M12 2 5 11h3l-5 7h18l-5-7h3ZM12 18v4",
        "eraser" => "M3 14 14 3l7 7L10 21H8ZM8 9l7 7M11 21h10",
        "road" => "M8 3 3 21M16 3l5 18M12 4v3m0 4v3m0 4v3",
        "fence" => "M4 21V5l2-2 2 2v16M16 21V5l2-2 2 2v16M2 9h20M2 16h20",
        "wall" => "M2 5h20v14H2ZM2 12h20M8 5v7M16 12v7",
        "stairs" => "M2 20v-5h6v-5h6V5h7v15Z",
        "minimize" => "M4 12h16",
        "maximize" => "M5 5h14v14H5Z",
        "restore" => "M4 8h12v12H4ZM8 8V4h12v12h-4",
        "speed" => "M4 19a10 10 0 1 1 16 0H4ZM12 14l5-6M12 14v.2",
        "grip" => "M8 5h.2M8 12h.2M8 19h.2M15 5h.2M15 12h.2M15 19h.2",
        "animation" => "M2 3h7v6H2ZM15 15h7v6h-7ZM9 6h6q4 0 4 4v1M16 9l3 3 3-3M15 18H9q-4 0-4-4v-1M2 15l3-3 3 3",
        "layout" => "M3 4h18v16H3ZM15 4v16M15 11h6M3 15h12",
        "import" => "M12 2v13M7 10l5 5 5-5M3 14v6h18v-6",
        "build" => "M3 7l9-5 9 5v10l-9 5-9-5ZM3 7l9 5 9-5M12 12v10M7.5 4.5l9 5",
        "drawer" => "M3 5h7l2 2h9v13H3ZM4 11h16M11 15h2",
        "collapse" => "M5 9l7 7 7-7",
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
        "water" => "M2 7q2.5-3 5 0t5 0 5 0 5 0M2 12q2.5-3 5 0t5 0 5 0 5 0M2 17q2.5-3 5 0t5 0 5 0 5 0",
        "video" => "M3 4h18v16H3ZM3 8h18M8 4l3 4M14 4l3 4M10 11v6l5-3Z",
        "script" => "M7 7l-5 5 5 5M17 7l5 5-5 5M14 4l-4 16",
        "close" => "M6 6l12 12M6 18 18 6",
        "eye" => "M2 12q10-14 20 0-10 14-20 0ZM9 12a3 3 0 1 0 6 0 3 3 0 1 0-6 0",
        "hide" => "M4 4l16 16M2 12q4-6 7-6M15 6q4 2 7 6M4 14q7 7 14 2",
        "more" => "M5 12h1M12 12h1M19 12h1",
        "trash" => "M4 6h16M9 6V3h6v3M6 6l1 15h10l1-15M10 10v7M14 10v7",
        "undo" => "M9 5 3 11l6 6M3 11h11q7 0 7 8",
        "back_to_view" => "M11 5 4 12l7 7M4 12h16",
        "redo" => "m15 5 6 6-6 6M21 11H10q-7 0-7 8",
        "open" => "M3 19V5h6l3 3h8v3M3 19l4-8h15l-4 8Z",
        "save" => "M4 4h12l4 4v12H4ZM8 4v5h7V4M8 20v-7h8v7",
        "focus" => "M3 9V4h5M16 4h5v5M21 15v5h-5M8 20H3v-5M8 12a4 4 0 1 0 8 0 4 4 0 1 0-8 0",
        "home" => "M3 11 12 3l9 8M6 9v11h12V9M10 20v-7h4v7",
        "grid" => "M3 3h18v18H3ZM9 3v18M15 3v18M3 9h18M3 15h18",
        "framing" => "M3 9V4h5M16 4h5v5M21 15v5h-5M8 20H3v-5M9 5v14M15 5v14M4 9h16M4 15h16",
        "realtime" => "M21 12a9 9 0 1 1-9-9 9 9 0 0 1 9 9ZM12 6v6l4 2",
        "expand" => "M9 4H4v5M4 4l6 6M15 20h5v-5M20 20l-6-6M15 4h5v5M9 20H4v-5",
        "wire" => "M3 7 12 2l9 5v10l-9 5-9-5ZM3 7l9 5 9-5M12 2v20M3 17l9-5 9 5",
        "camera" => "M3 6h12v12H3ZM15 10l6-4v12l-6-4",
        "light" => {
            "M8 12a4 4 0 1 1 8 0 4 4 0 1 1-8 0M12 2v2M12 20v2M2 12h2M20 12h2M5 5l1.5 1.5M17.5 17.5 19 19M19 5l-1.5 1.5M6.5 17.5 5 19"
        }
        "layers" => "M3 7 12 2l9 5-9 5ZM3 12l9 5 9-5M3 17l9 5 9-5",
        "classic" => "M10 5H4v15h15v-6M13 4h7v7M20 4 10 14",
        "props" => "M3 6h4m5 0h9M3 12h11m5 0h2M3 18h4m5 0h9M8 4h3v4H8ZM15 10h3v4h-3ZM8 16h3v4H8Z",
        "down" => "M4 7h16l-8 10Z",
        "right" => "M7 4l10 8-10 8Z",
        "chevron" => "m9 5 7 7-7 7",
        "dots" => "M12 4a2 2 0 1 1 0 4a2 2 0 1 1 0-4M12 10a2 2 0 1 1 0 4a2 2 0 1 1 0-4M12 16a2 2 0 1 1 0 4a2 2 0 1 1 0-4",
        "lock" => "M5 10h14v11H5ZM8 10V7a4 4 0 0 1 8 0v3M12 14v3",
        "unlock" => "M5 10h14v11H5ZM8 10V7a4 4 0 0 1 8 0M12 14v3",
        "info" => "M3 12a9 9 0 1 0 18 0 9 9 0 1 0-18 0ZM12 11v5M12 7v.5",
        "hierarchy" => "M3 3h6v6H3ZM6 9v10h7M6 12h7M13 9h7v5h-7ZM13 17h7v5h-7Z",
        "scene" => "M3 16l4-11 12-2-4 6ZM3 16l12-7 6 10-9 3ZM19 3l2 16M15 9l4-6",
        "star" => "M12 1.5l3.2 6.8 7.5.9-5.5 5.1 1.5 7.4-6.7-3.6-6.7 3.6 1.5-7.4-5.5-5.1 7.5-.9Z",
        "type" => "M7 2l5 8H2ZM14 13h8v8h-8ZM2 17a4.5 4.5 0 1 1 9 0 4.5 4.5 0 0 1-9 0",
        "list" => "M3 5h2M9 5h12M3 12h2M9 12h12M3 19h2M9 19h12",
        "directory" => "M1 5Q1 3 3 3h6l2.5 3H21q2 0 2 2v11q0 2-2 2H3q-2 0-2-2Z",
        "directory-open" => "M2 18V5q0-2 2-2h5l3 3h8v2H6ZM1 21l5.5-11H24l-5 11Z",
        "reset" => "M4 9a8 8 0 1 1 0 6M4 3v6h6",
        "play" => "M6 4v16l14-8Z",
        "stop" => "M5 5h14v14H5Z",
        "check" => "m5 12 5 5L20 6",
        "move" => "M12 2v20M2 12h20M9 5l3-3 3 3M9 19l3 3 3-3M5 9l-3 3 3 3M19 9l3 3-3 3",
        _ => "M3 7 12 2l9 5v10l-9 5-9-5ZM3 7l9 5 9-5M12 12v10",
    };
    let paint = if matches!(name, "down" | "right" | "dots" | "star" | "directory" | "directory-open" | "type") {
        r#"fill="black""#
    } else {
        r#"fill="none" stroke="black" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round""#
    };
    let source = format!(
        r#"<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><path d="{path}" {paint}/></svg>"#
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
        _ if node.components.iter().any(|c| c == "WaterFlowComponent") => "water",
        _ if node.components.iter().any(|c| c == "ClimateComponent") => "light",
        _ if node.components.iter().any(|c| c == "AnimatorComponent") => "animation",
        _ if node.meshes == 0 => "layers",
        _ => "cube",
    }
}

fn node_tint(symbol: &str) -> u32 {
    match symbol {
        "light" => GOLD,
        "camera" | "image" | "grid" => BLUE,
        "animation" => 0xc1a3ff,
        "audio" => GREEN,
        _ => SOFT,
    }
}

fn axis_tint(axis: &str) -> u32 {
    match axis {
        "X" | "R" => RED,
        "Y" | "G" => GREEN,
        "Z" | "B" => BLUE,
        _ => SOFT,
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
    row()
        .size(px(14.))
        .flex_none()
        .rounded(px(2.))
        .border_1()
        .border_color(rgb(EDGE))
        .bg(rgb(0x191919))
        .hover(|b| b.border_color(rgb(SOFT)))
        .when(enabled, |b| b.bg(rgb(CURRENT)).child(icon("check", TEXT, 12.)))
}

fn section(
    symbol: &str,
    title: &str,
    slot: usize,
    folded: bool,
    enabled: Option<bool>,
    mixed: bool,
    cx: &mut Context<Studio>,
) -> Div {
    let tint = match symbol {
        "wire" | "script" => GREEN,
        "light" => GOLD,
        "animation" => 0xc1a3ff,
        "move" | "image" | "grid" | "water" => BLUE,
        _ => TEXT,
    };
    row()
        .flex_none()
        .h(px(27.))
        .pl(px(5.))
        .bg(rgb(HEAD))
        .border_y_1()
        .border_color(rgb(EDGE))
        .on_mouse_down(MouseButton::Right, cx.listener(move |s, _, w, cx| {
            s.section_options(slot, w, cx);
        }))
        .child(row().flex_1().min_w_0().h_full().gap_1().cursor_pointer()
            .child(icon(if folded { "right" } else { "down" }, TEXT, 12.))
            .child(icon(symbol, tint, 15.))
            .when_some(enabled, |bar, checked| bar.child(checkbox(checked && !mixed)
                .when(mixed, |b| b.child(label("−", GOLD)))
                .on_mouse_down(MouseButton::Left, cx.listener(move |s, _, _, cx| {
                    cx.stop_propagation();
                    if s.inspector_ready() {
                        s.entry = None;
                        s.session.text = None;
                        s.request(json!({"op":"property","id":s.doc.id,"index":slot-2,"name":"Enabled","value":!checked}));
                    }
                }))))
            .child(label(title, TEXT).font_weight(FontWeight::SEMIBOLD).flex_1().truncate())
            .on_mouse_down(MouseButton::Left, cx.listener(move |s, e: &MouseDownEvent, _, cx| {
                if e.modifiers.alt {
                    s.fold_all_sections(!folded);
                } else {
                    s.toggle_section(slot);
                }
                cx.notify();
            })))
        .child(row().id(("component-menu", slot)).size(px(20.)).justify_center().cursor_pointer()
            .hover(|b| b.bg(rgb(HOVER)))
            .child(icon("dots", TEXT, 14.))
            .tooltip(|_, cx| cx.new(|_| Hint("组件选项")).into())
            .on_click(cx.listener(move |s, _, w, cx| s.section_options(slot, w, cx))))
}

fn heading(symbol: &str, title: &str) -> Div {
    row()
        .gap(px(6.))
        .font_weight(FontWeight::SEMIBOLD)
        .child(icon(symbol, SOFT, 15.))
        .child(label(title, TEXT))
}

fn dock_handle(panel: layout::Panel, cx: &mut Context<Studio>) -> Div {
    row()
        .h_full()
        .cursor(CursorStyle::OpenHand)
        .on_mouse_down(MouseButton::Left, cx.listener(move |s, e: &MouseDownEvent, _, cx| {
            s.session.docking = Some(layout::Drag { panel, origin: e.position, target: None });
            cx.notify();
        }))
}

fn dock_preview(drag: layout::Drag, target: layout::Target) -> Div {
    use layout::{Panel, Target};
    let name = match drag.panel {
        Panel::Details => "细节",
        Panel::Outliner => "世界大纲",
        Panel::Drawer => "底部面板",
    };
    let block = |active| div().flex_1().size_full()
        .rounded(px(2.)).bg(rgb(if active { ACTIVE } else { HOVER }));
    let pair = |left| {
        let selected = |top| matches!(target, Target::Side { left: l, top: t } if l == left && t == top);
        column().w(px(16.)).h_full().gap(px(2.))
            .child(block(selected(true))).child(block(selected(false)))
    };
    let map = column().w(px(78.)).h(px(32.)).p(px(2.)).gap(px(2.)).bg(rgb(BLACK))
        .child(row().flex_1().min_h_0().gap(px(2.))
            .child(pair(true))
            .child(column().flex_1().h_full().gap(px(2.)).child(block(false))
                .when(matches!(target, Target::Bottom { full: false }), |c| c.child(block(true))))
            .child(pair(false)))
        .when(matches!(target, Target::Bottom { full: true }), |c| c.child(div().h(px(8.)).bg(rgb(ACTIVE))));
    row().h(px(42.)).justify_center().gap(px(12.)).bg(rgb(PANEL))
        .child(map)
        .child(label(name, TEXT).font_weight(FontWeight::SEMIBOLD))
        .child(label(target.caption(), BLUE))
        .child(label("松开停靠    Esc 取消", SOFT))
}

fn panel_title(symbol: &str, title: &str, panel: layout::Panel, cx: &mut Context<Studio>) -> impl IntoElement + use<> {
    dock_handle(panel, cx)
        .id(("dock-tab",panel as usize))
        .tooltip(|_, cx| cx.new(|_| Hint("拖动标签停靠到窗口左侧或右侧，可上下换位")).into())
        .px(px(13.))
        .gap(px(7.))
        .flex_none()
        .rounded_t(px(4.))
        .border_t_1().border_color(rgb(ACTIVE))
        .bg(rgb(PANEL))
        .child(icon(symbol, SOFT, 16.))
        .child(label(title, TEXT).font_weight(FontWeight::SEMIBOLD))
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
        .flex_none()
        .gap(px(7.))
        .px(px(13.))
        .cursor_pointer()
        .rounded_t(px(4.))
        .border_t_1().border_color(rgb(BLACK))
        .when(active, |b| b.bg(rgb(PANEL)).border_color(rgb(ACTIVE)))
        .hover(|b| b.bg(rgb(HEAD)))
        .child(icon(symbol, if active { BLUE } else { MUTED }, 16.))
        .child(label(title, if active { TEXT } else { SOFT }))
        .on_click(cx.listener(move |s, e: &gpui::ClickEvent, w, cx| {
            if e.click_count() == 2 && matches!(action, Action::View(_)) {
                s.act(Action::Expand, w, cx);
            } else {
                s.act(action, w, cx);
            }
        }))
        .into_any_element()
}

struct Hint(&'static str);

#[derive(Clone)]
struct AssetDrag(PathBuf, Option<model_inspector::Part>);

impl Render for AssetDrag {
    fn render(&mut self, _: &mut Window, _: &mut Context<Self>) -> impl IntoElement {
        let name = self.1.as_ref().map(|p| p.name.clone())
            .unwrap_or_else(|| self.0.file_name().unwrap_or_default().to_string_lossy().into_owned());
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
        {
            return;
        }
        if drag.1.is_none() && asset_menu::apply_label(&drag.0).is_none() {
            self.drop_media(target, &drag.0);
            cx.notify();
            return;
        }
        if asset_menu::apply_op(&drag.0) != Some("attachScript") || !self.doc.group.contains(&target) {
            self.select(target);
        }
        if let Some(part) = &drag.1 {
            self.request(json!({"op":"modelPart","path":drag.0,"part":part,"id":target}));
        } else {
            self.apply_asset(&drag.0);
        }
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
    probe: Option<gpui::WeakEntity<Studio>>,
    cx: &mut Context<Studio>,
) -> Div {
    let geometry = std::rc::Rc::new(std::cell::Cell::new(None));
    let measure = geometry.clone();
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
                if !studio.inspector_ready() {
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
        Action::Tool(Tool::Move) => "移动  W    按住 V 从选中物体的顶点拖到另一顶点",
        Action::Tool(Tool::Rotate) => "旋转    E",
        Action::Tool(Tool::Scale) => "缩放    R",
        Action::Axis(_) => "沿指定轴拖动，再次点击解除锁定",
        Action::Undo => "撤销    Ctrl+Z",
        Action::Redo => "重做    Ctrl+Y",
        Action::Open => "打开场景或项目    Ctrl+O",
        Action::Hub => "打开项目中心，保留当前编辑窗口",
        Action::Save => "保存    Ctrl+S",
        Action::Import => "在模型工作台中打开 FBX、OBJ、GLB 或 glTF",
        Action::Remove(_) => "移除组件",
        Action::Focus => "聚焦对象    F",
        Action::Home => "返回主摄像机    Home",
        Action::EditView(views::Command::Quad) => "切换单视图和四视图    Alt+4",
        Action::EditView(views::Command::Pin) => "固定或解除摄像机画中画    Alt+P",
        Action::EditView(views::Command::Preview) => "切换摄像机画中画",
        Action::EditView(views::Command::Dismiss) => "收起画中画，再次选择摄像机时恢复",
        Action::EditView(views::Command::Show) => "显示摄像机画中画",
        Action::EditView(views::Command::Swap(_)) => "交换到主视口编辑",
        Action::Snap => "增量吸附    拖动时按住 Ctrl",
        Action::Pivot => "切换整体中心和各自轴心，控制旋转与缩放",
        Action::LocalAxes => "切换全局和局部坐标轴",
        Action::ShowAll => "恢复临时隐藏的对象    Shift+H",
        Action::Expand => "最大化或还原视口    Shift+Space",
        Action::Grid => "显示网格    G",
        Action::ToggleDrawer(false) => "展开或收起内容浏览器    Ctrl+Space",
        Action::ToggleDrawer(true) => "展开或收起输出日志",
        Action::Wire => "切换线框",
        Action::Projection => "切换透视与正交投影",
        Action::PlaneView => "切换到 XY 平面编辑，再次单击还原视角",
        Action::Live => "持续刷新着色效果与帧率",
        Action::ViewTool(view_tools::Command::Back) => "返回切换摄像机之前的编辑视角",
        Action::Refresh => "刷新资源    Ctrl+R",
        Action::Menu(Menu::Context) => "对象操作",
        Action::Menu(Menu::Create) => "创建游戏对象",
        Action::Classic => "在完整编辑器中打开",
        Action::Menu(Menu::Assets) => "在当前目录创建 FBX 模型、脚本、预制体或文件夹",
        Action::Menu(Menu::Projects) => "新建或打开项目，以使用 Assets 目录",
        Action::RevealAsset => "在资源管理器中定位所选资源",
        Action::Diagnose => "检查所有 C# 脚本，不运行代码    F6",
        Action::OpenSource => "在 C# 工程中打开脚本并定位到出错行",
        Action::ApplyPrefab => "将当前对象及子层级覆盖写入关联预制体",
        Action::RefreshPrefab => "预览模板冲突，选择保留哪些实例属性、组件和删除记录",
        Action::Tiles(tiles::Tool::Connect) => "图集从当前编号起连续 16 格，按上右下左的 1、2、4、8 掩码自动拼接",
        Action::Tiles(tiles::Tool::Solid) => "设当前层为碰撞层，再按一次关闭碰撞。金色线框表示碰撞区域。",
        Action::Tiles(tiles::Tool::PreviousRow | tiles::Tool::NextRow) => "选择图集上一行或下一行",
        Action::Tiles(_) => "左键拖动画笔，松开提交一笔，Ctrl+Z 撤销，Esc 退出",
        Action::RevertPrefab => "从磁盘还原实例，保留根节点名称、启用状态和变换",
        Action::KeepTransforms(true) => "将所选对象的运行时局部位置复制到编辑场景，停止后可撤销",
        Action::KeepTransforms(false) => "取回当前局部位置、旋转和缩放，停止后可撤销",
        Action::RestartBridge => "重新启动渲染进程并重新加载当前场景",
        Action::RecoverLatest => "从检测到的最新自动备份恢复为未保存场景",
        Action::DismissRecovery => "忽略此次自动备份恢复提示",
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
        .gap(px(4.))
        .h(px(20.))
        .px(px(if text.is_empty() { 4. } else { 6. }))
        .rounded(px(2.))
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
        Action::EditView(views::Command::Swap(slot)) => 85 + slot,
        Action::EditView(views::Command::Quad) => 88,
        Action::EditView(views::Command::Pin) => 89,
        Action::EditView(views::Command::Preview) => 90,
        Action::EditView(views::Command::Dismiss) => 92,
        Action::EditView(views::Command::Show) => 93,
        Action::Pivot => 15,
        Action::LocalAxes => 16,
        Action::ShowAll => 17,
        Action::Menu(menu) => menu as usize + 60,
        Action::Axis(axis) => axis + 20,
        Action::Reload => 30,
        Action::Reset => 31,
        Action::Refresh => 32,
        Action::RevealAsset => 39,
        Action::ApplyPrefab => 40,
        Action::RevertPrefab => 41,
        Action::RefreshPrefab => 55,
        Action::Tiles(tool) => 20_000 + tool as usize,
        Action::Diagnose => 42,
        Action::OpenSource => 43,
        Action::RevealSource => 44,
        Action::Profiler => 45,
        Action::ScenePerformance => 810,
        Action::SceneDirector => 891,
        Action::SurfaceTools(tool) => match tool { "fabric"=>895, "distance"=>896, _=>897 },
        Action::KeepTransforms(true) => 46,
        Action::KeepTransforms(false) => 47,
        Action::Hub => 48,
        Action::ApplyAsset => 49,
        Action::PlaneView => 50,
        Action::RestartBridge => 51,
        Action::RecoverLatest => 52,
        Action::DismissRecovery => 53,
        Action::RestoreBackup => 54,
        Action::ToggleDrawer(console) => 56 + console as usize,
        Action::AnimationController => 58,
        Action::SkySettings => 91,
        Action::Workspace("matrix") => 59,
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
    fn header(&self, maximized: bool, cx: &mut Context<Self>) -> Div {
        use toolbar::{control, group};
        let s = &self.session;
        let mut menu = row()
            .h(px(30.))
            .flex_none()
            .pl(px(7.))
            .bg(rgb(BLACK))
            .child(
                row()
                    .id("project-hub")
                    .gap(px(6.))
                    .px(px(5.))
                    .h_full()
                    .cursor_pointer()
                    .hover(|b| b.bg(rgb(HEAD)))
                    .child(logo(20.))
                    .child(label("淬光引擎", TEXT).font_weight(FontWeight::SEMIBOLD))
                    .tooltip(|_, cx| cx.new(|_| Hint(hint(Action::Hub, "", false))).into())
                    .on_click(cx.listener(|s, _, w, cx| s.act(Action::Hub, w, cx))),
            )
            .child(divider());
        for (caption, kind) in [
            ("文件", Menu::File),
            ("编辑", Menu::Edit),
            ("模式", Menu::Modes),
            ("资源", self.asset_menu()),
            ("游戏对象", Menu::Create),
            ("组件", Menu::Components),
            ("窗口", Menu::Window),
            ("帮助", Menu::Help),
        ] {
            let active = matches!(kind, Menu::Components) && self.editing(Field::Component);
            let caption = if matches!(kind, Menu::Modes) {
                s.world.mode.map_or(caption, world::Mode::title)
            } else {caption};
            menu = menu.child(toolbar::menu(caption, kind, active, cx));
        }
        use gpui::WindowControlArea;
        menu = menu.child(
            row()
                .flex_1().min_w_0().h_full().justify_end().pr_3()
                .window_control_area(WindowControlArea::Drag)
                .when_some(self.doc.project_file.file_stem(), |bar, project| {
                    bar.child(icon("folder", MUTED, 14.))
                        .child(label(project.to_string_lossy(), SOFT).ml_1().max_w(px(180.)).truncate())
                        .child(divider())
                })
                .child(icon("scene", GOLD, 15.))
                .child(label(&self.doc.name, TEXT).ml_1().max_w(px(200.)).truncate())
                .when(self.doc.dirty(), |b| b.child(label(" *", GOLD))),
        );
        menu = menu.child(caption_buttons(maximized));

        if let Some(drag) = s.docking && let Some(target) = drag.target {
            return column().flex_none().child(menu).child(dock_preview(drag, target));
        }

        // Equal flexible sides keep Play centered, including during a hot reload.
        let side = || row().flex_1().min_w_0().gap(px(6.));
        let edit = !s.playing;
        let files = side()
            .child(group()
                .child(control("save", "", Action::Save, false, edit, cx))
                .child(control("open", "", Action::Open, false, edit, cx)))
            .child(group()
                .child(control("undo", "", Action::Undo, false, edit && (self.doc.undo || s.world.draft()), cx))
                .child(control("redo", "", Action::Redo, false, edit && self.doc.redo, cx)))
            .child(divider())
            .child(group()
                .child(control("plus", "添加", Action::Menu(Menu::Create), false, edit, cx))
                .child(control("import", "导入", Action::Import, false, edit, cx)))
            .child(group().child(match self.selected_file().and_then(|file| project::resource_extension(&file.path)) {
                Some(".prefab") => control("open", "编辑预制体", Action::OpenAsset, false, edit, cx),
                Some(".cgmat" | ".cgmi") => control("open", "编辑材质", Action::OpenAsset, false, edit, cx),
                Some(".cgfx") => control("open", "编辑特效", Action::OpenAsset, false, edit, cx),
                Some(".cgstate" | ".cganim" | ".cgrig2d" | ".cgclip") => control("animation", "编辑动画", Action::OpenAsset, false, edit, cx),
                _ if s.layout.preset == 1 => control("plus", "UI 预制体", Action::CreateAsset(project::NewAsset::UiPrefab), false, edit && self.doc.project_explicit, cx),
                _ if s.layout.preset == 2 => control("console", "调试窗口", Action::Desk(team::Panel::Trace), false, true, cx),
                _ if s.layout.preset == 3 || self.doc.nodes.get(self.doc.id).is_some_and(|n| n.controller.is_some()) =>
                    control("animation", "动画控制器", Action::AnimationController, false, edit, cx),
                _ => control("scene", "项目场景", Action::Desk(team::Panel::Scenes), false, self.doc.project_explicit, cx),
            }));
        let play = group()
            .child(control(
                if s.playing { "stop" } else { "play" },
                "",
                Action::Play,
                s.playing,
                true,
                cx,
            ))
            .child(control("pause", "", Action::Pause, s.paused, s.playing, cx))
            .child(control("step", "", Action::Step, false, s.playing, cx));
        let windows = side()
            .justify_end()
            .when(s.playing, |bar| {
                bar.child(group().child(control("reset", "", Action::Reload, false, true, cx)))
            })
            .child(group().child(control(
                "build", "构建", Action::Dialog(commands::DialogPage::Build), false, edit, cx,
            )))
            .child(group().child(control("search", "", Action::Search, false, !self.wide, cx)))
            .when(self.classic.is_some(), |bar| {
                bar.child(group().child(control(
                    "classic",
                    "完整编辑器",
                    Action::Classic,
                    false,
                    edit,
                    cx,
                )))
            })
            .child(group().child(toolbar::menu(layout::PRESETS[s.layout.preset], Menu::Layout, false, cx)));
        column().flex_none().child(menu).child(
            row()
                .id("editor-toolbar")
                .h(px(42.))
                .flex_none()
                .px(px(6.))
                .bg(rgb(PANEL))
                .border_b_1()
                .border_color(rgb(EDGE))
                .child(files)
                .child(play)
                .child(windows),
        )
        .when_some(s.blueprint_banner.as_ref().filter(|_| s.playing && s.paused), |bar, message| {
            bar.child(row().h(px(28.)).px_3().gap_2().bg(rgb(0x493523))
                .child(icon("pause", GOLD, 15.))
                .child(label(message, GOLD).truncate().min_w_0().flex_1())
                .child(button("play", "继续", Action::Pause, false, cx))
                .child(button("step", "蓝图单步", Action::Step, false, cx)))
        })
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
            .line_height(px(17.))
            .gap(px(3.))
            .px(px(3.))
            .flex_1()
            .min_w_0()
            .overflow_hidden()
            .bg(rgb(0x191919))
            .border_1()
            .border_color(rgb(if active { ACTIVE } else { EDGE }))
            .rounded(px(2.))
            .cursor_text()
            .child(icon("search", MUTED, 15.))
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
                        .child(icon("close", SOFT, 13.))
                        .on_mouse_down(
                            MouseButton::Left,
                            cx.listener(move |s, _, _, cx| {
                                cx.stop_propagation();
                                s.session.text = None;
                                if project {
                                    s.set_asset_search(String::new());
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
        fn finish_drag(
            studio: &mut Studio,
            target: Option<usize>,
            event: &gpui::MouseUpEvent,
            cx: &mut Context<Studio>,
        ) {
            let Some((child, start)) = studio.session.hierarchy_drag.take() else {
                return;
            };
            if target == Some(child) {
                studio.select(child);
            } else if !studio.session.playing
                && !studio.session.busy
                && !studio.loading
                && !studio.saving
                && f32::from(event.position.y - start.y).abs() > 4.
            {
                let ids = if studio.doc.group.contains(&child) {
                    studio.doc.ids()
                } else {
                    vec![child]
                };
                let parent = target.map_or(-1, |id| id as i64);
                studio.request(json!({"op":"reparent","id":child,"ids":ids,"parent":parent}));
            }
            cx.notify();
        }

        let searching = !self.doc.filter.trim().is_empty();
        let divider = self.doc.scene_divider();
        let collapsed = self.session.hierarchy_collapsed && !searching && divider.is_none();
        let count = self.doc.rows().len() + if divider.is_some() { 2 } else { 0 };
        let title = row()
            .h(px(30.))
            .bg(rgb(BLACK))
            .flex_none()
            .child(panel_title("hierarchy", "世界大纲", layout::Panel::Outliner, cx))
            .child(label(format!("{} 个对象", self.doc.object_count()), MUTED).ml_2())
            .child(div().flex_1())
            .child(row().id("quick-placement").size(px(23.)).justify_center().rounded_sm()
                .when(self.session.placement_palette, |b| b.bg(rgb(CURRENT)))
                .hover(|b| b.bg(rgb(HOVER))).cursor_pointer()
                .child(icon("cube", BLUE, 16.))
                .tooltip(|_, cx| cx.new(|_| Hint("快速放置 · 拖动到视口")).into())
                .on_click(cx.listener(|s, _, w, cx| s.act(Action::Palette, w, cx))))
            .child(
                row()
                    .id("hierarchy-options")
                    .size(px(20.))
                    .justify_center()
                    .hover(|b| b.bg(rgb(HOVER)))
                    .child(icon("dots", TEXT, 14.))
                    .tooltip(|_, cx| cx.new(|_| Hint("选中对象操作")).into())
                    .on_click(cx.listener(|s, _, w, cx| s.act(Action::Menu(Menu::Context), w, cx))),
            );
        let tools = row()
            .h(px(34.))
            .flex_none()
            .px(px(7.))
            .gap(px(4.))
            .border_b_1()
            .border_color(rgb(EDGE))
            .child(self.search(false, cx))
            .child(
                row()
                    .id("hierarchy-create")
                    .w(px(29.))
                    .h(px(23.))
                    .cursor_pointer()
                    .justify_center()
                    .hover(|b| b.bg(rgb(HOVER)))
                    .child(icon("plus", GREEN, 17.))
                    .child(icon("down", TEXT, 11.))
                    .tooltip(|_, cx| cx.new(|_| Hint("创建游戏对象")).into())
                    .on_click(cx.listener(|s, _, w, cx| s.act(Action::Menu(Menu::Create), w, cx))),
            );

        let scene = row()
            .h(px(23.))
            .line_height(px(16.))
            .bg(rgb(0x303030))
            .flex_none()
            .on_mouse_down(
                MouseButton::Right,
                cx.listener(|s, _, w, cx| {
                    s.object_context(None, w, cx);
                }),
            )
            .on_mouse_up(
                MouseButton::Left,
                cx.listener(|s, e, _, cx| {
                    finish_drag(s, None, e, cx);
                }),
            )
            .when(searching, |bar| {
                bar.child(label(format!("搜索结果  ({count})"), SOFT).ml_2())
            })
            .when(!searching, |bar| {
                bar.child(
                    row()
                        .id("scene-foldout")
                        .h_full()
                        .pl(px(8.))
                        .flex_1()
                        .min_w_0()
                        .hover(|b| b.bg(rgb(HOVER)))
                        .child(icon(if collapsed { "right" } else { "down" }, TEXT, 15.))
                        .child(icon("scene", GOLD, 15.))
                        .child(
                            label(self.doc.scene_name(), TEXT)
                                .ml(px(2.))
                                .truncate()
                                .font_weight(FontWeight::SEMIBOLD),
                        )
                        .when(self.doc.dirty, |b| b.child(label("*", TEXT).flex_none()))
                        .on_click(cx.listener(|s, _, _, cx| {
                            s.session.hierarchy_collapsed = !s.session.hierarchy_collapsed;
                            cx.notify();
                        })),
                )
                .child(
                    row()
                        .id("scene-options")
                        .w(px(22.))
                        .h_full()
                        .justify_center()
                        .hover(|b| b.bg(rgb(HOVER)))
                        .child(icon("more", TEXT, 15.))
                        .tooltip(|_, cx| cx.new(|_| Hint("场景文件操作")).into())
                        .on_click(cx.listener(|s, _, w, cx| s.act(Action::Menu(Menu::File), w, cx))),
                )
            });

        let tree = gpui::uniform_list(
            "tree",
            count,
            cx.processor(move |studio, range: std::ops::Range<usize>, _, cx| {
                if let Some(check) = studio.check.as_mut() {
                    check.peak_rows = check.peak_rows.max(range.len());
                }
                let layout = studio.session.layout;
                let width = if layout.split() { layout.tree_width } else { studio.session.right };
                let max_indent = (width - 150.).max(0.);
                range.map(|line| {
                        let offset = if let Some(split) = divider {
                            if line == 0 || line == split + 1 {
                                let group = usize::from(line != 0);
                                let folded = studio.doc.scene_folded(group);
                                let name = if group == 0 { "常驻场景 (Persistent)" } else { studio.doc.scene_name() };
                                return row()
                                    .id(("play-scene", group))
                                    .w_full().h(px(22.)).pl(px(8.)).line_height(px(16.))
                                    .bg(rgb(0x303030)).hover(|b| b.bg(rgb(HOVER))).cursor_pointer()
                                    .child(icon(if folded { "right" } else { "down" }, TEXT, 15.))
                                    .child(icon("scene", if group == 0 { BLUE } else { GOLD }, 15.))
                                    .child(label(name, TEXT).ml(px(2.)).truncate().font_weight(FontWeight::SEMIBOLD))
                                    .on_click(cx.listener(move |s, _, _, cx| {
                                        s.doc.toggle_scene(group);
                                        cx.notify();
                                    }));
                            }
                            if line <= split { 1 } else { 2 }
                        } else { 0 };
                        let (index, depth, children) = studio.doc.rows()[line - offset];
                        let node = &studio.doc.nodes[index];
                        let selected = index == studio.doc.id || studio.doc.group.contains(&index);
                        let fg = if selected {
                            0xffffff
                        } else if !node.state.enabled {
                            MUTED
                        } else if node.prefab.is_some() {
                            BLUE
                        } else {
                            TEXT
                        };
                        let hidden = studio.session.hidden.contains(&index);
                        let eye_hint = if studio.session.playing {
                            "临时切换游戏和关卡视口中的显示，不影响对象的启用状态"
                        } else {
                            "仅切换编辑视口可见性 · H 隐藏 · I 隔离 · Shift+H 恢复"
                        };
                        let visible = row()
                            .id(("visible", index))
                            .w(px(25.))
                            .h_full()
                            .flex_none()
                            .justify_center()
                            .when(!hidden, |b| {
                                b.opacity(0.55).group_hover("hierarchy-row", |b| b.opacity(1.))
                            })
                            .hover(|b| b.bg(rgb(BLACK)))
                            .child(icon(if hidden { "hide" } else { "eye" }, if hidden { GOLD } else { SOFT }, 14.))
                            .tooltip(move |_, cx| cx.new(|_| Hint(eye_hint)).into())
                            .on_mouse_down(
                                MouseButton::Left,
                                cx.listener(move |s, _, _, cx| {
                                    cx.stop_propagation();
                                    let ids = if s.doc.group.contains(&index) { s.doc.ids() } else { vec![index] };
                                    s.set_visibility(if hidden { "show" } else { "hide" }, ids);
                                }),
                            );
                        let arrow = row()
                            .ml(px(1. + (depth as f32 * 14.).min(max_indent)))
                            .w(px(15.))
                            .h_full()
                            .flex_none()
                            .when(children, |b| {
                                let symbol = if studio.doc.is_collapsed(index) {
                                    "right"
                                } else {
                                    "down"
                                };
                                b.child(icon(symbol, fg, 15.)).on_mouse_down(
                                    MouseButton::Left,
                                    cx.listener(move |s, _, _, cx| {
                                        cx.stop_propagation();
                                        s.doc.toggle_branch(index);
                                        cx.notify();
                                    }),
                                )
                            });
                        row()
                            .id(("node", index))
                            .group("hierarchy-row")
                            .w_full()
                            .h(px(22.))
                            .line_height(px(16.))
                            .pr(px(4.))
                            .when(selected, |b| b.bg(rgb(CURRENT)))
                            .when(!selected, |b| {
                                b.when(index % 2 == 0, |b| b.bg(rgb(0x282828)))
                                    .hover(|b| b.bg(rgb(HOVER)))
                            })
                            .drag_over::<AssetDrag>(|b, _, _, _| b.bg(rgb(CURRENT)))
                            .on_drop(cx.listener(move |s, asset: &AssetDrag, _, cx| {
                                s.drop_asset(asset, index, cx);
                            }))
                            .child(visible)
                            .child(arrow)
                            .child(icon(node_icon(node), if selected || !node.state.enabled {
                                fg
                            } else {
                                node_tint(node_icon(node))
                            }, 15.))
                            .child(if index == studio.doc.id && studio.editing(Field::RenameInTree) {
                                studio.editor_field(cx).ml(px(2.))
                            } else {
                                label(&node.name, fg).ml(px(5.)).flex_1().truncate()
                            })
                            .on_mouse_down(
                                MouseButton::Right,
                                cx.listener(move |s, _, w, cx| {
                                    cx.stop_propagation();
                                    s.object_context(Some(index), w, cx);
                                }),
                            )
                            .on_mouse_up(
                                MouseButton::Left,
                                cx.listener(move |s, e, _, cx| {
                                    finish_drag(s, Some(index), e, cx);
                                }),
                            )
                            .on_mouse_down(
                                MouseButton::Left,
                                cx.listener(move |s, event: &MouseDownEvent, w, cx| {
                                    // Keep the Inspector target until release when wiring a reference.
                                    if event.modifiers.control
                                        || event.modifiers.shift
                                        || event.click_count > 1
                                    {
                                        s.choose_nodes(index, event.modifiers.control, event.modifiers.shift);
                                    } else {
                                        s.session.hierarchy_drag = Some((index, event.position));
                                    }
                                    if event.click_count == 2 {
                                        s.act(Action::Focus, w, cx);
                                    }
                                    cx.notify();
                                }),
                            )
                    })
                    .collect::<Vec<_>>()
            }),
        )
        .size_full()
        .track_scroll(&self.tree);

        column()
            .when(self.session.layout.split(), |b| b.flex_1().min_h_0())
            .when(!self.session.layout.split(), |b| b.h(px(self.session.outliner)).flex_none())
            .bg(rgb(PANEL))
            .overflow_hidden()
            .child(title)
            .child(tools)
            .when(self.session.placement_palette && !self.session.playing, |b| b.child(self.placement_tiles(cx)))
            .when(divider.is_none(), |b| b.child(scene))
            .child(
                div()
                    .flex_1()
                    .min_h_0()
                    .overflow_hidden()
                    .on_mouse_down(
                        MouseButton::Right,
                        cx.listener(|s, _, w, cx| {
                            s.object_context(None, w, cx);
                        }),
                    )
                    .when(!collapsed, |b| b.child(tree)),
            )
    }

    fn placement_tiles(&self, cx: &mut Context<Self>) -> Div {
        let mut tiles = column().flex_none().p_1().bg(rgb(BLACK)).gap_1();
        for trio in [
            [("cube","立方体"), ("sphere","球体"), ("cylinder","圆柱")],
            [("plane","平面"), ("capsule","胶囊"), ("camera","摄像机")],
            [("light","点光"), ("spotLight","聚光"), ("sun","平行光")],
        ] {
            let mut band = row().gap_1();
            for (kind, name) in trio {
                let owner = cx.weak_entity();
                band = band.child(row().id(kind).flex_1().min_w_0().h(px(24.))
                    .justify_center().bg(rgb(HEAD)).hover(|b| b.bg(rgb(CURRENT))).cursor_pointer()
                    .rounded_sm().child(label(name, TEXT).text_size(px(12.)))
                    .on_click(cx.listener(move |s, _, w, cx| s.act(Action::Place(kind), w, cx)))
                    .on_drag(ShapeDrag(kind), move |drag, _, _, cx| {
                        let owner = owner.clone();
                        cx.new(|cx| {
                            cx.on_release(move |_, cx| {
                                let _ = owner.update(cx, |s, _| s.cancel_placement());
                            }).detach();
                            *drag
                        })
                    }));
            }
            tiles = tiles.child(band);
        }
        tiles
    }

    fn inspector_folded(&self, slot: usize) -> bool {
        if self.session.detail_filter.trim().is_empty() {
            self.session.folded.contains(&slot)
        } else {
            self.session.filtered_folds.contains(&slot)
        }
    }

    // Search results open independently of the user's normal collapse state.
    fn inspector_folds_mut(&mut self) -> &mut std::collections::HashSet<usize> {
        if self.session.detail_filter.trim().is_empty() {
            &mut self.session.folded
        } else {
            &mut self.session.filtered_folds
        }
    }

    fn toggle_section(&mut self, slot: usize) {
        let folds = self.inspector_folds_mut();
        if !folds.insert(slot) {
            folds.remove(&slot);
        }
        if matches!(self.session.text.as_ref().map(|t|t.field),Some(Field::Property(i,_)) if i+2 == slot)
        {
            self.session.text = None;
        }
        if slot == 0 {
            self.entry = None;
        }
    }

    fn fold_all_sections(&mut self, folded: bool) {
        self.inspector_folds_mut().clear();
        if folded {
            let count = self.doc.nodes[self.doc.id].components.len();
            self.inspector_folds_mut().extend(0..count + 2);
            self.entry = None;
            if matches!(
                self.session.text.as_ref().map(|t| t.field),
                Some(Field::Property(..))
            ) {
                self.session.text = None;
            }
        }
    }

    fn section_options(&mut self, slot: usize, w: &mut Window, cx: &mut Context<Self>) {
        let fold = if self.inspector_folded(slot) {
            "展开"
        } else {
            "折叠"
        };
        let count = self.doc.group.len();
        let suffix = if count > 1 { format!("（{count} 个对象）") } else { String::new() };
        let remove = format!("移除组件{suffix}");
        let reset = format!("重置组件{suffix}");
        let paste = format!("粘贴组件值{suffix}");
        let apply_preset = format!("应用数值预设…{suffix}");
        let mut options = vec![fold, "全部展开", "全部折叠"];
        if !self.session.playing && slot != 1 {
            options.push(if slot == 0 {
                "重置变换"
            } else {
                remove.as_str()
            });
            if slot >= 2 {
                options.push(if count > 1 { "复制当前对象的组件值" } else { "复制组件值" });
                options.push(&reset);
                options.push(if count > 1 { "保存当前对象的数值预设…" } else { "保存数值预设…" });
                options.push(&apply_preset);
                if self.session.component_copied { options.push(&paste); }
            }
        }
        match commands::choose(options.into_iter(), w) {
            Some(0) => self.toggle_section(slot),
            Some(1) => self.fold_all_sections(false),
            Some(2) => self.fold_all_sections(true),
            Some(3) if slot == 0 => self.act(Action::Reset, w, cx),
            Some(3) if slot >= 2 => self.act(Action::Remove(slot - 2), w, cx),
            Some(6) if slot >= 2 && self.inspector_ready() => self.save_component_preset(slot-2,cx),
            Some(7) if slot >= 2 && self.inspector_ready() => self.load_component_preset(slot-2,cx),
            Some(choice @ (4 | 5 | 8)) if slot >= 2 && self.inspector_ready() => {
                let op = match choice { 4 => "copyComponent", 5 => "resetComponent", _ => "pasteComponentValues" };
                self.request(json!({"op":op, "id":self.doc.id, "ids":self.doc.ids(), "index":slot-2}));
            }
            _ => return,
        }
        cx.notify();
    }

    fn layer_field(&self, cx: &mut Context<Self>) -> impl IntoElement + use<> {
        let name = match self.doc.selected_layer() {
            Some(layer) => self.doc.layer_name(layer).map(str::to_owned)
                .unwrap_or_else(|| format!("未命名层 {layer}")),
            None => "—".into(),
        };
        row()
            .id("object-layer")
            .flex_1()
            .min_w_0()
            .h(px(22.))
            .border_1()
            .border_color(rgb(EDGE))
            .rounded(px(2.))
            .bg(rgb(0x363636))
            .hover(|b| b.bg(rgb(HOVER)))
            .cursor_pointer()
            .px_1()
            .child(
                label(name, TEXT)
                    .truncate()
                    .flex_1(),
            )
            .child(icon("down", TEXT, 11.))
            .tooltip(|_, cx| cx.new(|_| Hint("设置所选对象的层 (Layer)，可在项目设置中配置层名称和碰撞矩阵")).into())
            .on_click(cx.listener(|s, _, w, cx| {
                if s.inspector_ready() {
                    s.act(Action::Menu(Menu::Layers), w, cx);
                }
            }))
    }

    fn axis_label_width(&self) -> f32 {
        (self.session.right * 0.32 - 20.).clamp(48., 170.)
    }

    fn property_axis(
        &self,
        component: usize,
        index: usize,
        axis: &str,
        cx: &mut Context<Self>,
    ) -> impl IntoElement + use<> {
        let field = &self.doc.nodes[self.doc.id].properties[component].fields[index];
        let mixed = self.doc.mixed(component, field) == Some(true);
        let id = Field::Property(component, index);
        let editing = self.editing(id);
        let details = if let Some(hint) = &field.tooltip {
            format!("{}\n{hint}", field.name)
        } else {
            field.name.clone()
        };
        row()
            .id(("vector-axis", (component << 32) | index))
            .h(px(22.))
            .min_w_0()
            .flex_1()
            .gap(px(2.))
            .cursor_text()
            .tooltip(move |_, cx| cx.new(|_| FieldHint(details.clone())).into())
            .child(label(axis, axis_tint(axis)).w(px(10.)).flex_none())
            .child(
                row()
                    .h_full()
                    .flex_1()
                    .min_w_0()
                    .rounded(px(2.))
                    .bg(rgb(0x191919))
                    .border_1()
                    .border_color(rgb(if editing { ACTIVE } else { EDGE }))
                    .hover(|b| b.border_color(rgb(SOFT)))
                    .child(if editing {
                        self.editor_field(cx)
                    } else {
                        label(if mixed { "—" } else { field.value.as_str().unwrap_or("") }, if mixed { GOLD } else { TEXT })
                            .font_family("Segoe UI")
                            .px(px(3.))
                            .truncate()
                    }),
            )
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(move |s, _, _, cx| {
                    if !s.inspector_ready() {
                        return;
                    }
                    let value = &s.doc.nodes[s.doc.id].properties[component].fields[index].value;
                    s.entry = None;
                    s.begin_text(id, value.as_str().unwrap_or("").to_owned());
                    cx.notify();
                }),
            )
    }

    fn transform_axis(&self, axis: usize, cx: &mut Context<Self>) -> impl IntoElement + use<> {
        let col = axis % 3;
        let editing = self.entry.as_ref().filter(|(i, _)| *i == axis);
        let value = editing
            .map(|(_, text)| format!("{text}|"))
            .unwrap_or_else(|| {
                let n = self.doc.nodes[self.doc.id].state.values[axis];
                if self.doc.group.iter().any(|&id| self.doc.nodes[id].state.values[axis] != n) {
                    return "—".to_owned();
                }
                // World canvases often use sub-centimetre scale factors.
                if n != 0. && n.abs() < 0.01 {
                    n.to_string()
                } else {
                    format!("{n:.3}")
                        .trim_end_matches('0')
                        .trim_end_matches('.')
                        .to_owned()
                }
            });
        let selected = editing.is_some() || self.scrub.as_ref().is_some_and(|s| s.axis == axis);
        row()
            .id(("number", axis))
            .flex_1()
            .min_w_0()
            .h(px(22.))
            .gap(px(2.))
            .cursor(CursorStyle::ResizeLeftRight)
            .child(label(["X", "Y", "Z"][col], [RED, GREEN, BLUE][col]).w(px(10.)).flex_none())
            .child(
                row()
                    .h_full()
                    .flex_1()
                    .min_w_0()
                    .px(px(3.))
                    .rounded(px(2.))
                    .bg(rgb(0x191919))
                    .border_1()
                    .border_color(rgb(if selected { ACTIVE } else { EDGE }))
                    .hover(|b| b.border_color(rgb(SOFT)))
                    .child(label(value, TEXT).font_family("Segoe UI").truncate()),
            )
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(move |s, e: &MouseDownEvent, _, cx| {
                    if !s.inspector_ready() {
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

    fn object_header(&self, node: &document::Node, cx: &mut Context<Self>) -> Div {
        let parent = node.parent;
        let same_parent = self
            .doc
            .group
            .iter()
            .all(|&id| self.doc.nodes[id].parent == parent);
        let parent_name = if !same_parent {
            "—"
        } else if parent < 0 {
            "无"
        } else {
            &self.doc.nodes[parent as usize].name
        };
        let color = if node.prefab.is_some() { BLUE } else { node_tint(node_icon(node)) };
        let enabled_hint = if self.session.playing {
            "启用或停用运行中的对象，停止后还原"
        } else {
            "启用或停用场景对象，影响运行和保存"
        };
        let name = row()
            .h(px(22.))
            .gap(px(5.))
            .child(
                row()
                    .id("enabled")
                    .cursor_pointer()
                    .child(if self.doc.group.iter().any(|&i| self.doc.nodes[i].state.enabled != node.state.enabled) {
                        checkbox(false).child(label("−", GOLD))
                    } else { checkbox(node.state.enabled) })
                    .tooltip(move |_,cx| cx.new(|_| Hint(enabled_hint)).into())
                    .on_click(cx.listener(|s, _, w, cx| s.act(Action::Enabled, w, cx))),
            )
            .child(
                row()
                    .flex_1()
                    .min_w_0()
                    .h_full()
                    .bg(rgb(0x191919))
                    .rounded(px(2.))
                    .px_1()
                    .border_1()
                    .border_color(rgb(if self.editing(Field::Rename) {
                        ACTIVE
                    } else {
                        EDGE
                    }))
                    .child(if self.editing(Field::Rename) {
                        self.editor_field(cx)
                    } else {
                        label(&node.name, TEXT).truncate()
                    })
                    .when(!self.session.playing, |b| b.cursor_text().on_mouse_down(
                        MouseButton::Left,
                        cx.listener(|s, _, w, cx| s.act(Action::InspectorRename, w, cx)),
                    )),
            );
        let details = row()
            .h(px(22.))
            .gap_1()
            .child(label("父级", TEXT))
            .child(
                row()
                    .id("object-parent")
                    .flex_1()
                    .min_w_0()
                    .h_full()
                    .px_1()
                    .rounded(px(2.))
                    .bg(rgb(0x303030))
                    .child(label(parent_name, SOFT).truncate().flex_1())
                    .when(same_parent && parent >= 0, |r| {
                        r.cursor_pointer()
                            .hover(|b| b.bg(rgb(HOVER)))
                            .child(icon("focus", SOFT, 12.))
                            .tooltip(|_, cx| cx.new(|_| Hint("在层级中定位父对象")).into())
                            .on_click(cx.listener(move |s, _, _, cx| {
                                s.select(parent as usize);
                                s.reveal();
                                cx.notify();
                            }))
                    }),
            )
            .child(label("层", TEXT).ml_1())
            .child(self.layer_field(cx));
        row()
            .gap(px(6.))
            .px(px(8.))
            .py(px(6.))
            .child(
                row()
                    .id("object-actions")
                    .cursor_pointer()
                    .child(icon(node_icon(node), color, 29.))
                    .child(icon("down", TEXT, 10.))
                    .tooltip(|_, cx| cx.new(|_| Hint("对象操作")).into())
                    .on_click(cx.listener(|s, _, w, cx| s.act(Action::Menu(Menu::Context), w, cx))),
            )
            .child(
                column()
                    .gap(px(3.))
                    .min_w_0()
                    .flex_1()
                    .child(name)
                    .child(details)
                    .when(self.session.playing && parent == -1 && self.doc.group.is_empty(), |b| {
                        let id = self.doc.id;
                        let keep = self.doc.persistent_root(id);
                        b.child(row().id("object-persistent").h(px(22.)).gap_1().cursor_pointer()
                            .child(checkbox(keep))
                            .child(label("跨场景常驻", TEXT))
                            .tooltip(|_, cx| cx.new(|_| Hint("切换关卡时保留此对象及其子级，仅本次运行有效")).into())
                            .on_click(cx.listener(move |s, _, _, _| {
                                if s.inspector_ready() && s.doc.id == id {
                                    s.request(json!({"op":"persistent","id":id,"value":!keep}));
                                }
                            })))
                    }),
            )
    }

    fn file_inspector(&self, file: &project::Entry, cx: &mut Context<Self>) -> Div {
        if model_studio::renderable(&file.path) {
            return self.model_panel(file, cx);
        }
        let ext = project::resource_extension(&file.path);
        let kind = ext
            .and_then(project::resource_label)
            .unwrap_or_else(|| match file.icon {
                "image" => "纹理",
                "script" => "脚本",
                "cube" => "模型",
                "wire" => "模型工作台工程",
                "props" => "脚本配置",
                _ => "资源",
            });
        let root = &self.session.assets.root;
        let path = file
            .path
            .strip_prefix(root.parent().unwrap_or(root))
            .unwrap_or(&file.path)
            .to_string_lossy()
            .replace('\\', "/");
        let action = |text: &'static str, command| {
            row()
                .id(format!("file-action-{text}"))
                .h(px(20.))
                .px_2()
                .flex_none()
                .justify_center()
                .rounded(px(2.))
                .cursor_pointer()
                .bg(rgb(0x363636))
                .border_1()
                .border_color(rgb(EDGE))
                .hover(|b| b.bg(rgb(HOVER)))
                .child(label(text, TEXT))
                .on_click(cx.listener(move |s, _, w, cx| s.act(command, w, cx)))
        };
        let open = match ext {
            Some(".prefab") => "编辑预制体",
            Some(".cgstate") => "编辑控制器",
            _ if file.icon == "cube" => "编辑模型",
            _ if file.icon == "wire" => "打开工程",
            _ => "打开",
        };
        let mut body = column()
            .flex_1()
            .min_h_0()
            .line_height(px(16.))
            .child(
                row()
                    .flex_none()
                    .p_2()
                    .gap_2()
                    .child(icon(
                        file.icon,
                        if file.icon == "script" { GREEN } else { TEXT },
                        30.,
                    ))
                    .child(
                        column()
                            .flex_1()
                            .min_w_0()
                            .child(
                                label(&file.title, TEXT)
                                    .font_weight(FontWeight::SEMIBOLD)
                                    .truncate(),
                            )
                            .child(label(kind, SOFT)),
                    )
                    .when(file.openable || ext == Some(".prefab"), |b| b.child(action(open, Action::OpenAsset))),
            )
            .child(
                row()
                    .h(px(22.))
                    .px_2()
                    .flex_none()
                    .bg(rgb(HEAD))
                    .border_y_1()
                    .border_color(rgb(EDGE))
                    .child(label("资源路径", TEXT).font_weight(FontWeight::SEMIBOLD)),
            )
            .child(
                row()
                    .id("inspector-asset-path")
                    .px_2()
                    .h(px(24.))
                    .flex_none()
                    .child(label(&path, TEXT).truncate().flex_1())
                    .tooltip(move |_, cx| cx.new(|_| FieldHint(path.clone())).into()),
            )
            .child(
                row()
                    .px_2()
                    .pb_2()
                    .gap_1()
                    .flex_none()
                    .child(action("复制路径", Action::CopyAssetPath))
                    .child(action("定位", Action::RevealAsset))
                    .when(ext == Some(".prefab") && !self.session.playing, |b| b.child(action("实例化", Action::ApplyAsset)))
                    .when(!self.session.playing, |bar| {
                        bar.when_some(asset_menu::apply_label(&file.path), |bar, text| {
                            bar.child(action(text, Action::ApplyAsset))
                        })
                    }),
            );
        if file.icon == "image" {
            body = body.child(
                div().flex_1().min_h_0().bg(rgb(BLACK)).child(
                    img(file.path.clone())
                        .size_full()
                        .object_fit(gpui::ObjectFit::Contain)
                        .with_fallback(|| label("无法预览图片", MUTED).p_2().into_any_element()),
                ),
            );
        } else if file.icon == "script" {
            body = body.child(ScriptPreview(file.path.clone()));
        }
        body
    }

    fn detail_search(&self, cx: &mut Context<Self>) -> Div {
        let active = self.editing(Field::Details);
        let value = &self.session.detail_filter;
        row()
            .flex_none()
            .mx(px(7.))
            .my(px(5.))
            .px(px(5.))
            .gap(px(4.))
            .h(px(24.))
            .line_height(px(17.))
            .cursor_text()
            .rounded(px(3.))
            .bg(rgb(0x191919))
            .border_1()
            .border_color(rgb(if active { ACTIVE } else { EDGE }))
            .child(icon("search", if value.is_empty() { MUTED } else { BLUE }, 15.))
            .child(if active {
                self.editor_field(cx)
            } else if value.is_empty() {
                label(if self.session.only_favorites { "搜索收藏的属性" } else { "搜索属性或组件" }, MUTED).flex_1().truncate()
            } else {
                label(value, TEXT).flex_1().truncate()
            })
            .child(row().id("favorite-fields").size(px(19.)).justify_center().cursor_pointer()
                .child(icon("star", if self.session.only_favorites { GOLD } else { MUTED }, 14.))
                .tooltip(|_,cx| cx.new(|_| Hint("切换收藏的属性 · 右键字段名可收藏或重置")).into())
                .on_mouse_down(MouseButton::Left,cx.listener(|s,_,_,cx|{
                    cx.stop_propagation();
                    s.session.only_favorites = !s.session.only_favorites;
                    s.session.text = None;
                    s.inspector = gpui::ScrollHandle::new();
                    cx.notify();
                })))
            .when(!value.is_empty(), |b| {
                b.child(
                    row()
                        .id("clear-detail-search")
                        .size(px(18.))
                        .justify_center()
                        .cursor_pointer()
                        .rounded(px(2.))
                        .hover(|b| b.bg(rgb(HOVER)))
                        .tooltip(|_, cx| cx.new(|_| Hint("清空属性搜索")).into())
                        .child(icon("close", TEXT, 14.))
                        .on_mouse_down(MouseButton::Left, cx.listener(|s, _, _, cx| {
                            cx.stop_propagation();
                            s.session.text = None;
                            s.set_detail_filter(String::new());
                            cx.notify();
                        })),
                )
            })
            .on_mouse_down(MouseButton::Left, cx.listener(|s, _, _, cx| {
                s.begin_text(Field::Details, s.session.detail_filter.clone());
                cx.notify();
            }))
            .on_mouse_down_out(cx.listener(|s, _, _, cx| {
                if s.editing(Field::Details) {
                    s.session.text = None;
                    cx.notify();
                }
            }))
    }

    fn inspector(&self, media: Option<&project::Entry>, mut environment: Option<gpui::ScrollAnchor>, cx: &mut Context<Self>) -> Div {
        if let Some(mode) = self.session.world.mode {
            return self.world_tools(mode, cx);
        }
        if self.session.director.open && !self.session.playing {
            return self.director_panel(cx);
        }
        let pinned = self.session.pinned_inspector.and_then(|key| self.doc.nodes.iter().position(|n| n.view_key == key));
        if let Some(index) = pinned && (index != self.doc.id || !self.doc.group.is_empty()) {
            return self.pinned_details(index, cx);
        }
        let file = self.selected_file().filter(|entry| {
            pinned.is_none() && !entry.media
                && entry.icon != "folder"
                && !self.loading
                && !self.editing(Field::Component)
        });
        let inspecting_object = media.is_none() && file.is_none();
        let panel = column()
            .flex_1()
            .min_h_0()
            .bg(rgb(PANEL))
            .child(
                row()
                    .h(px(30.))
                    .bg(rgb(BLACK))
                    .flex_none()
                    .child(panel_title("props", "细节", layout::Panel::Details, cx))
                    .when(inspecting_object && !self.doc.group.is_empty(), |b| {
                        b.child(label(format!("   已选 {} 项", self.doc.group.len()), SOFT))
                    })
                    .child(div().flex_1())
                    .when(inspecting_object && !self.session.playing && self.doc.group.is_empty()
                        && self.doc.nodes.get(self.doc.id).is_some_and(|n| n.view_key != 0), |b| {
                        b.child(self.pin_inspector_button(cx))
                    })
                    .when(inspecting_object && self.session.playing, |b| {
                        b.child(label(if self.session.paused { "已暂停" } else { "运行中" }, BLUE))
                    })
                    .when(inspecting_object && !self.doc.nodes.is_empty(), |b| {
                        b.child(
                            row()
                                .id("inspector-options")
                                .size(px(20.))
                                .justify_center()
                                .cursor_pointer()
                                .hover(|b| b.bg(rgb(HOVER)))
                                .child(icon("dots", SOFT, 14.))
                                .tooltip(|_, cx| cx.new(|_| Hint("细节面板选项")).into())
                                .on_click(cx.listener(|s, _, w, cx| {
                                    let mut choices = vec!["在大纲中定位", "全部展开", "全部折叠"];
                                    if !s.session.playing && !s.doc.project_root.as_os_str().is_empty() {
                                        choices.push("重新加载检查器配置");
                                    }
                                    match commands::choose(choices.into_iter(), w) {
                                        Some(0) => s.reveal(),
                                        Some(1) => s.fold_all_sections(false),
                                        Some(2) => s.fold_all_sections(true),
                                        Some(3) if s.inspector_ready() =>
                                            s.request(json!({"op":"reloadInspector","id":s.doc.id,"ids":s.doc.ids()})),
                                        _ => return,
                                    }
                                    cx.notify();
                                })),
                        )
                    })
                    .when(!inspecting_object, |b| {
                        b.child(
                            row()
                                .id("close-asset-inspector")
                                .size(px(20.))
                                .justify_center()
                                .cursor_pointer()
                                .hover(|b| b.bg(rgb(HOVER)))
                                .child(icon("close", TEXT, 14.))
                                .tooltip(|_, cx| cx.new(|_| Hint("返回场景对象   Esc")).into())
                                .on_click(cx.listener(|s, _, _, cx| {
                                    s.dismiss_media();
                                    s.session.selected_asset = None;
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
        let panel = panel
            .drag_over::<AssetDrag>(|b, _, _, _| b.border_1().border_color(rgb(BLUE)))
            .on_drop(cx.listener(|s, asset: &AssetDrag, _, cx| {
                s.drop_asset(asset, s.doc.id, cx);
            }));
        if let Some(file) = file {
            return panel.child(self.file_inspector(file, cx));
        }
        let Some(node) = self.doc.nodes.get(self.doc.id) else {
            return panel;
        };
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
        let panel = panel.child(self.detail_search(cx));
        let query = DetailFilter::new(&self.session.detail_filter);
        let transform = query.within(&["变换 Transform"]);
        let transforms = [
            ("位置", "Position Location Translation X Y Z"),
            ("旋转", "Rotation X Y Z"),
            ("缩放", "Scale X Y Z"),
        ];
        let favorites = self.session.only_favorites;
        let field_selection = (!self.doc.group.is_empty()).then(|| Arc::new(self.doc.ids()));
        let show_transform = !favorites && (!ui || root_mode == Some("WorldSpace"))
            && transforms.iter().any(|(label, aliases)| transform.matches(&[label, aliases]));
        let hide_transform = self.inspector_folded(0);
        let mut found = show_transform
            || !favorites && query.matches(&["名称 Name 父级 Parent 层 Layer 启用 Enabled"]);
        let mut content = column()
            .flex_none()
            .line_height(px(16.))
            .gap(px(2.))
            .pb_4()
            .child(self.object_header(node, cx))
            .when(self.session.playing, |b| {
                if self.doc.runtime_only_selection() {
                    return b.child(label("运行时创建，停止后移除", BLUE).px_3().pb_1());
                }
                b.child(
                    row()
                        .px_3()
                        .gap_1()
                        .pb_1()
                        .child(label("临时修改，停止后还原", BLUE).flex_1().truncate())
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
                ).when(!node.play_edits.is_empty(), |b| {
                    if self.doc.group.is_empty() { b.child(self.play_edits(node, cx)) }
                    else { b.child(label("单选对象可检查和保留其手调参数", SOFT).px_3().pb_1()) }
                })
            })
            .when(!self.doc.group.is_empty() && !self.session.playing, |b| {
                b.child(
                    column()
                        .px_3()
                        .gap_1()
                        .child(
                            row()
                                .child(label("批量编辑共享属性", BLUE)
                                    .text_size(px(12.)).truncate().flex_1())
                                .child(button("grid", "属性矩阵", Action::Workspace("matrix"), false, cx)),
                        )
                        .child(label("— 表示多个值 · 修改后统一应用", MUTED).text_size(px(11.))),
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
                            .child(button("", "同步", Action::RefreshPrefab, false, cx))
                            .child(button("", "还原", Action::RevertPrefab, false, cx)),
                    )
                },
            )
            .when_some(node.model_source.as_deref().filter(|_| self.doc.group.is_empty() && !self.session.playing && !self.session.game), |b,path| {
                b.child(self.scene_model_link(path,cx))
            })
            .when_some(tiles::limits(node).filter(|_| self.doc.group.is_empty() && !self.session.playing && !self.session.game), |b,(columns,rows,layers,solid)| {
                use tiles::Tool as T;
                let s = &self.session.tiles;
                let on = s.target==Some(self.doc.id);
                let brush = |tool| on && s.tool==tool;
                let layer = s.layer.min(layers-1);
                let tile = s.tile.min(columns*rows-1);
                b.child(column().px_2().py_1().gap_1().bg(rgb(HEAD)).text_size(px(12.))
                    .child(row().gap_1()
                        .child(label("瓦片",BLUE).flex_1())
                        .child(button("","画笔",Action::Tiles(T::Brush),brush("brush"),cx))
                        .child(button("","擦除",Action::Tiles(T::Erase),brush("erase"),cx))
                        .child(button("","矩形",Action::Tiles(T::Rectangle),brush("rect"),cx))
                        .child(button("","填充",Action::Tiles(T::Fill),brush("fill"),cx))
                        .when(on,|b|b.child(button("","退出",Action::Tiles(T::Exit),false,cx))))
                    .when(on,|b| b
                        .child(row().gap_1()
                            .child(label(format!("编号 {} / {}",tile,columns*rows-1),TEXT).flex_1())
                            .child(button("","↑",Action::Tiles(T::PreviousRow),false,cx))
                            .child(button("","↓",Action::Tiles(T::NextRow),false,cx))
                            .child(button("","−",Action::Tiles(T::Previous),false,cx))
                            .child(button("","＋",Action::Tiles(T::Next),false,cx))
                            .child(button("","拼接",Action::Tiles(T::Connect),s.connect,cx)))
                        .child(row().gap_1()
                            .child(label(format!("第 {} 层，共 {} 层",layer,layers),TEXT).flex_1())
                            .child(button("","−",Action::Tiles(T::PreviousLayer),false,cx))
                            .child(button("","＋",Action::Tiles(T::NextLayer),false,cx))
                            .child(button("","碰撞层",Action::Tiles(T::Solid),solid==layer as i64,cx)))
                        .child(label(if s.connect && tile+15>=columns*rows {"拼接需要从当前编号连续的 16 格"} else {"左键绘制  ·  Ctrl+Z 撤销  ·  Esc 退出"},MUTED).text_size(px(11.)))))
            })
            .when(show_transform, |b| {
                b.child(section("move", "变换   Transform", 0, hide_transform, None, false, cx))
            });
        for (r, (title, aliases)) in transforms.into_iter().enumerate() {
            if hide_transform || !show_transform || !transform.matches(&[title, aliases]) {
                continue;
            }
            let mut values = row()
                .w_full()
                .pl(px(18.))
                .pr(px(7.))
                .h(px(22.))
                .gap_1()
                .child(
                    label(title, TEXT)
                        .w(px(self.axis_label_width()))
                        .flex_none(),
                );
            for col in 0..3 {
                values = values.child(self.transform_axis(3 * r + col, cx));
            }
            if !self.session.playing && self.doc.group.is_empty() {
                let range = 3 * r..3 * r + 3;
                let default = if r == 2 { 1. } else { 0. };
                let changed = node.state.values[range.clone()] != [default; 3];
                let tip = ["重置位置", "重置旋转", "重置缩放"][r];
                values = values.child(
                    row()
                        .id(("reset-transform-row", r))
                        .size(px(18.))
                        .flex_none()
                        .justify_center()
                        .rounded(px(2.))
                        .when(changed, |b| {
                            b.cursor_pointer()
                                .hover(|b| b.bg(rgb(HOVER)))
                                .tooltip(move |_, cx| cx.new(|_| Hint(tip)).into())
                                .child(icon("reset", GOLD, 14.))
                                .on_click(cx.listener(move |s, _, _, cx| {
                                    if s.loading || s.saving || s.session.busy || s.session.playing
                                        || !s.doc.group.is_empty() {
                                        return;
                                    }
                                    s.entry = None;
                                    s.session.text = None;
                                    s.change(|state| state.values[range.clone()].fill(default));
                                    cx.notify();
                                }))
                        }),
                );
            }
            content = content.child(values);
        }

        if !favorites && node.meshes > 0 && query.matches(&["网格 Mesh 三角形 Triangles 材质 颜色 叠加 Material Tint Color"]) {
            found = true;
            let folded = self.inspector_folded(1);
            content = content
                .child(section("cube", "网格", 1, folded, None, false, cx))
                .when(!folded, |b| {
                    b.child(
                        row()
                            .gap_3()
                            .pl(px(18.))
                            .h(px(22.))
                            .child(label("网格", SOFT))
                            .child(label(node.meshes.to_string(), TEXT))
                            .child(divider())
                            .child(label("三角形", SOFT))
                            .child(label(node.triangles.to_string(), TEXT)),
                    ).children(self.mesh_tint_rows(cx))
                });
        }
        for (i, component) in node.components.iter().enumerate() {
            if !self.doc.group.is_empty() && !self.doc.shared_component(i) { continue; }
            let name = if component == "ScriptComponent" {
                node.properties
                    .get(i)
                    .map(|info| info.name.as_str())
                    .filter(|name| !name.is_empty())
                    .unwrap_or("Script")
            } else {
                component.trim_end_matches("Component")
            };
            let symbol = if component == "ScriptComponent" {
                "script"
            } else if name.contains("Light") || matches!(name, "Climate" | "Environment") {
                "light"
            } else if name == "Animator" {
                "animation"
            } else if name.contains("Camera") {
                "camera"
            } else if name.contains("Collider") {
                "wire"
            } else if name == "MeshRenderer" || name == "RigidBody" || name == "LodGroup" {
                "cube"
            } else if name == "AudioSource" {
                "audio"
            } else if name == "WaterFlow" {
                "water"
            } else if name == "VideoPlayer" {
                "video"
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
            let folded = self.inspector_folded(i + 2);
            let script;
            let heading = match component.as_str() {
                "CanvasComponent" => "画布  Canvas",
                "RectTransformComponent" => "矩形变换  Rect Transform",
                "TextComponent" => "TMP 文字  Text",
                "SliderComponent" => "滑动条  Slider",
                "ScrollViewComponent" => "滑动框  Scroll View",
                "HorizontalLayoutGroupComponent" => "水平布局组  Horizontal Layout Group",
                "VerticalLayoutGroupComponent" => "垂直布局组  Vertical Layout Group",
                "GridLayoutGroupComponent" => "网格布局组  Grid Layout Group",
                "ContentSizeFitterComponent" => "内容尺寸适配器  Content Size Fitter",
                "LayoutElementComponent" => "布局元素  Layout Element",
                "MeshRendererComponent" => "网格渲染器  Mesh Renderer",
                "LodGroupComponent" => "多级细节与虚拟几何  LOD",
                "RectLightComponent" => "矩形面光源",
                "ReflectionProbeComponent" => "反射探针",
                "LightProbeVolumeComponent" => "光照探针体积",
                "PostProcessVolumeComponent" => "后处理体积",
                "DecalProjectorComponent" => "贴花投影器",
                "LayeredMaterialComponent" => "分层材质",
                "LocalFogVolumeComponent" => "局部体积雾",
                "ClothComponent" => "网格布料",
                "StrandComponent" => "柔性绳索",
                "SuspendedMotionComponent" => "悬挂摆动",
                "WaterFloatComponent" => "水面漂浮",
                "WaterReflectionComponent" => "透明水面倒影",
                "RadianceComponent" => "自发光与间接光",
                "SkyAtmosphereComponent" => "天空大气与云",
                "LensFlareComponent" => "镜头光晕",
                "WindZoneComponent" => "风场",
                "AirFlowComponent" => "三维气流域",
                "FluidFieldComponent" => "二维流场",
                "FluidEmitterComponent" => "流体交互",
                "CineCameraComponent" => "电影镜头",
                "WeatherDirectorComponent" => "天气联动",
                "MeshDistanceFieldComponent" => "网格距离场",
                "FoliagePatchComponent" => "草地植被",
                "TerrainRendererComponent" => "地形渲染器",
                "SceneCaptureComponent" => "场景捕获",
                "CaptureDisplayComponent" => "渲染纹理显示",
                "HighlightComponent" => "物体高亮",
                "LineRendererComponent" => "线条渲染器",
                "TrailRendererComponent" => "拖尾渲染器",
                "BillboardComponent" => "公告板",
                "Light2DComponent" => "灯光 2D",
                "ShadowCaster2DComponent" => "投影遮挡体 2D",
                "SpriteMaskComponent" => "精灵遮罩",
                "PixelPerfectCameraComponent" => "像素完美相机",
                "SortingGroup2DComponent" => "排序组",
                "AnimatorComponent" => "动画控制器  Animator",
                "AudioSourceComponent" => "音频源  Audio Source",
                "VisualLogicComponent" => "事件与动作  Visual Logic",
                "CharacterComponent" => "角色移动  Character",
                "CameraFollowComponent" => "镜头跟随  Camera Follow",
                "PickupComponent" => "拾取物  Pickup",
                "ParticlesComponent" => "粒子  Particles",
                "PointLightComponent" => "点光源  Point Light",
                "SpotLightComponent" => "聚光灯  Spot Light",
                "VideoPlayerComponent" => "视频播放器  Video Player",
                "RigidBodyComponent" => "刚体  Rigidbody",
                "CameraComponent" => "摄像机  Camera",
                "LightComponent" => "灯光  Light",
                "WaterFlowComponent" => "水流  Water Flow",
                "EnvironmentComponent" => "场景环境  Environment",
                "ClimateComponent" => "昼夜天气  Weather",
                "SpriteRendererComponent" => "精灵渲染器  Sprite Renderer",
                "Skeleton2DComponent" => "2D 骨骼角色  Skeleton 2D",
                "TilemapComponent" => "瓦片地图  Tilemap",
                "Rigidbody2DComponent" => "刚体 2D  Rigidbody 2D",
                "Collider2DComponent" => "碰撞体 2D  Collider 2D",
                "NavLinkComponent" => "导航连接  Nav Link",
                "NavAgentComponent" => "导航代理  Nav Agent",
                "ColliderComponent" => match node
                    .properties
                    .get(i)
                    .and_then(|info| info.fields.iter().find(|p| p.name == "Shape"))
                    .and_then(|p| p.value.as_str())
                {
                    Some("Sphere") => "球碰撞体  Sphere Collider",
                    Some("Box") => "盒碰撞体  Box Collider",
                    Some("Capsule") => "胶囊碰撞体  Capsule Collider",
                    Some("Cylinder") => "圆柱碰撞体  Cylinder Collider",
                    Some("ConvexHull") => "凸包碰撞体  Convex Hull Collider",
                    Some("StaticMesh") => "静态网格碰撞体  Static Mesh Collider",
                    _ => name,
                },
                "ScriptComponent" if name == "CuiGuang.LiveFlowPreset" => "流体预设  LiveFlowPreset",
                "ScriptComponent" if name == "CuiGuang.LiveFlowBrush" => "流体笔刷  LiveFlowBrush",
                "ScriptComponent" if name == "CuiGuang.LiveFlowDrift" => "随流漂移  LiveFlowDrift",
                "ScriptComponent" => {
                    script = format!("{name} (Script)");
                    &script
                }
                _ => name,
            };
            let filter = query.component(component, heading, name);
            let info = node.properties.get(i);
            let rect = component == "RectTransformComponent" && self.doc.group.is_empty();
            let visible_info = info.filter(|_| !folded || filter.active() || favorites);
            let rect_layout = visible_info
                .filter(|_| rect)
                .and_then(|info| self.rect_transform(i, info, ui, root_mode, &filter, cx));
            let mut fields = visible_info
                .filter(|_| !rect)
                .map(|info| detail_rows(component, &info.fields, &filter))
                .unwrap_or_default();
            if favorites {
                fields.retain(|field| self.session.favorite_fields.contains(&self.favorite_key(i, field.index)));
                if fields.is_empty() { continue; }
            }
            let nested_canvas = component == "CanvasComponent" && root_mode.is_none()
                && filter.matches(&["渲染模式 RenderMode"]);
            let animator = component == "AnimatorComponent" && !self.session.playing
                && filter.matches(&["动画状态机 控制器 Animation Controller State Machine cgstate"]);
            let video = component == "VideoPlayerComponent" && filter.matches(&["LibVLC"]);
            if filter.active() && fields.is_empty() && rect_layout.is_none()
                && !(enabled.is_some() && filter.matches(&["启用 Enabled"]))
                && !nested_canvas && !animator && !video
            {
                continue;
            }
            found = true;
            let mixed_enabled = info.and_then(|info| info.fields.iter().find(|p| p.name == "Enabled"))
                .is_some_and(|p| self.doc.mixed(i, p) == Some(true));
            let title = section(symbol, heading, i + 2, folded, enabled, mixed_enabled, cx);
            content = if component == "EnvironmentComponent" {
                content.child(title.id(("sky-section", i)).anchor_scroll(environment.take()))
            } else {
                content.child(title)
            };
            if folded {
                continue;
            }
            if nested_canvas {
                content =
                    content.child(label("渲染模式跟随根画布", MUTED).px_3().text_size(px(11.)));
            }
            if animator {
                let linked = node.controller.as_deref().and_then(|p| p.file_stem());
                content = content.child(
                    row().pl_3().pr_2().h(px(29.)).gap_2()
                        .child(icon("animation", 0xc1a3ff, 16.))
                        .child(label(linked.map_or_else(|| "未关联状态机".into(), |s| s.to_string_lossy()), SOFT)
                            .truncate().flex_1())
                        .child(button("", if linked.is_some() { "编辑控制器" } else { "新建控制器" },
                            Action::AnimationController, true, cx)),
                );
            }
            if video {
                content = content.child(
                    label("LibVLC · 运行后在游戏视口播放", BLUE)
                        .text_size(px(11.))
                        .px_3()
                        .my_1(),
                );
            }
            if let Some(layout) = rect_layout {
                content = content.child(layout);
            }
            if let Some(info) = info {
                let procedural_sky = component == "EnvironmentComponent"
                    && info.fields.iter().any(|p| p.kind == "panorama" && p.value == "");
                for DetailRow { index: j, header, vector } in fields {
                    let prop = &info.fields[j];
                    if self.doc.group.is_empty() && !query.active() && !favorites
                        && !inspector_tools::relevant(component, &info.fields, &prop.name) { continue; }
                    let Some(mixed) = self.doc.mixed(i, prop) else { continue; };
                    // Only the panorama shader samples the rotation angle.
                    if procedural_sky && prop.name == "SkyRotation" && self.doc.group.is_empty() {
                        if filter.active() {
                            content = content.child(label("导入天空贴图后可调整水平旋转", SOFT).px_3().my_1());
                        }
                        continue;
                    }
                    if component == "EnvironmentComponent" && prop.kind == "panorama" {
                        content = content.child(self.sky_inspector(i, prop, enabled != Some(false), cx));
                        continue;
                    }
                    if let Some(title) = header {
                        content = content.child(
                            row()
                                .flex_none()
                                .ml(px(18.))
                                .mr(px(7.))
                                .mt_1()
                                .h(px(22.))
                                .gap_2()
                                .child(
                                    label(title, TEXT)
                                        .font_weight(FontWeight::SEMIBOLD)
                                        .truncate(),
                                )
                                .child(div().flex_1().h(px(1.)).bg(rgb(HOVER))),
                        );
                    }
                    if let Some((name, axes)) = vector {
                        if axes.iter().enumerate().any(|(offset,_)|
                            self.doc.mixed(i,&info.fields[j + offset]).is_none()) { continue; }
                        let mut line = row().h(px(22.)).gap_1().pl(px(18.)).pr(px(7.)).child(
                            self.field_caption(i,j,axes.len(),inspector_field(component,name),self.axis_label_width(),field_selection.clone(),cx),
                        );
                        for (offset, axis) in axes.iter().enumerate() {
                            line = line.child(self.property_axis(i, j + offset, axis, cx));
                        }
                        content = content.child(line);
                        continue;
                    }
                    let caption = property_caption(component, prop);
                    if prop.kind.starts_with("asset:") {
                        let width = (self.session.right * 0.4 - 18.).clamp(70., 220.);
                        let title = self.field_caption(i, j, 1, caption, width, field_selection.clone(), cx);
                        content = content.child(self.asset_field(i, j, title, mixed, cx));
                        continue;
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
                    let swatch = matches!(prop.kind.as_str(), "rgb" | "argb");
                    let reference = prop.kind.starts_with("ref:");
                    let enum_field = options.is_some() || reference;
                    let canvas = component == "CanvasComponent";
                    let value = if mixed && !editable && drag.is_none() {
                        label("—  多个值", GOLD).truncate().flex_1()
                    } else if boolean {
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
                        (self.session.right * if limits.is_some() { 0.34 } else { 0.4 } - 18.)
                            .clamp(70., 220.);
                    content=content.child(row().id(("field",(i<<32)|j)).pl(px(18.)).pr(px(7.)).gap_1().h(px(if multiline {74.} else {22.})).flex_none()
                        .when(!details.is_empty() && drag.is_none() && !editable, |b|b.tooltip(move|_,cx|cx.new(|_|FieldHint(details.clone())).into()))
                        .child(self.field_caption(i,j,1,caption,label_width,field_selection.clone(),cx))
                        .when_some(limits,|b,range|b.child(slider_track(i,j,range.fraction(&text),drag.is_some(),
                            checks::slider_probe(self, &info.name, &prop.name, cx),cx)))
                        .child(row().min_w_0().h_full().when(multiline,|b|b.overflow_hidden())
                            .when(limits.is_some(),|b|b.w(px(62.)).flex_none())
                            .when(limits.is_none(),|b|b.flex_1())
                            .when(!boolean,|b|b.bg(rgb(if enum_field && !reference { 0x363636 } else { 0x191919 })).border_1().border_color(rgb(if editable{ACTIVE}else{EDGE})).rounded(px(2.)).px_1().hover(|b|b.border_color(rgb(SOFT))))
                            .when(swatch,|b|b.child(color::swatch(Some(i),j,prop,mixed,cx)))
                            .cursor_pointer().child(value)
                            .when(enum_field,|b|b.child(icon(if reference { "focus" } else { "down" },TEXT,11.)))
                            .when(system_font,|b|b.child(
                                row().id(("font-pick",(i<<32)|j)).px_1().hover(|b|b.bg(rgb(HOVER))).child(icon("down",TEXT,11.))
                                    .on_mouse_down(MouseButton::Left,cx.listener(move|s,_,window,cx|{
                                        cx.stop_propagation();
                                        if !s.inspector_ready() { return; }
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
                                if !s.inspector_ready() { return; }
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
                                        && let Some(selected)=items.get(choice) && (mixed || selected!=&text){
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
        if !found {
            content = content.child(
                row()
                    .justify_center()
                    .h(px(44.))
                    .gap(px(6.))
                    .child(icon("search", MUTED, 16.))
                    .child(label(if favorites { "未找到收藏项，右键字段名可收藏" } else { "没有匹配的属性或组件" }, SOFT)),
            );
        }
        let anchor = self.session.component_button.clone();
        let picking = self.editing(Field::Component);
        content = content.when(!self.session.playing, |b| b.child(
            row()
                .justify_center()
                .mt_1()
                .pt(px(12.))
                .border_t_1()
                .border_color(rgb(EDGE))
                .on_children_prepainted(move |buttons, _, _| anchor.set(buttons[0]))
                .child(
                    row()
                        .id("add-component")
                        .gap_1()
                        .w(px(162.))
                        .h(px(27.))
                        .justify_center()
                        .cursor_pointer()
                        .rounded(px(3.))
                        .border_1()
                        .border_color(rgb(EDGE))
                        .bg(rgb(if picking { CURRENT } else { HEAD }))
                        .hover(|b| b.bg(rgb(HOVER)))
                        .child(icon("plus", GREEN, 16.))
                        .child(label("添加组件", TEXT))
                        .when(!picking, |b| {
                            b.on_click(cx.listener(|s, _, w, cx| {
                                s.act(Action::Menu(Menu::Components), w, cx)
                            }))
                        }),
                ),
        ));
        panel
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

const SKY_SEARCH_TERMS: &str = "天空盒 全景图 全景贴图 skybox panorama hdri";

#[derive(Default)]
struct DetailFilter(Vec<String>);

impl DetailFilter {
    fn new(query: &str) -> Self {
        Self(query.split_whitespace().map(str::to_lowercase).collect())
    }

    fn active(&self) -> bool {
        !self.0.is_empty()
    }

    // A query such as "刚体 velocity.z" can match part of the component
    // title and part of a field. A title-only match reveals the whole group.
    fn within(&self, names: &[&str]) -> Self {
        if self.0.is_empty() {
            return Self::default();
        }
        let heading = names.join(" ").to_lowercase();
        Self(
            self.0.iter()
                .filter(|word| !heading.contains(word.as_str()))
                .cloned()
                .collect(),
        )
    }

    fn matches(&self, names: &[&str]) -> bool {
        if self.0.is_empty() {
            return true;
        }
        let labels = names.join(" ").to_lowercase();
        self.0.iter().all(|word| labels.contains(word.as_str()))
    }

    fn component(&self, component: &str, heading: &str, name: &str) -> Self {
        if self.0.is_empty() {
            return Self::default();
        }
        let alias = if component == "ScriptComponent" {
            "脚本"
        } else {
            picker::COMPONENTS.iter()
                .find(|(_, kind)| kind.eq_ignore_ascii_case(name))
                .map_or("", |(path, _)| *path)
        };
        let keywords = if component == "EnvironmentComponent" { SKY_SEARCH_TERMS } else { "" };
        self.within(&[component, heading, name, alias, keywords])
    }
}

struct DetailRow<'a> {
    index: usize,
    header: Option<&'a str>,
    vector: Option<(&'a str, &'static [&'static str])>,
}

// Keep original bridge indices, including for each axis of a vector. A hit
// on any axis shows the complete editable row, never a detached Y or Z.
fn detail_rows<'a>(
    component: &str,
    fields: &'a [document::Property],
    filter: &DetailFilter,
) -> Vec<DetailRow<'a>> {
    let mut rows = Vec::new();
    let mut header = None;
    let mut pending_header = None;
    let mut index = 0;
    while index < fields.len() {
        let prop = &fields[index];
        if prop.name == "Enabled" {
            index += 1;
            continue;
        }
        if prop.header.is_some() {
            header = prop.header.as_deref();
            pending_header = header;
        }
        let vector = vector_fields(&fields[index..]);
        let count = vector.map_or(1, |(_, axes)| axes.len());
        let caption = vector.map_or_else(
            || property_caption(component, prop),
            |(base, _)| inspector_field(component, base),
        );
        if !filter.active() || fields[index..index + count].iter().any(|field| {
            filter.matches(&[
                header.unwrap_or(""),
                caption,
                &field.name,
                field.caption.as_deref().unwrap_or(""),
            ])
        }) {
            rows.push(DetailRow {
                index,
                header: pending_header.take(),
                vector,
            });
        }
        index += count;
    }
    rows
}

fn property_caption<'a>(component: &str, prop: &'a document::Property) -> &'a str {
    if component == "CanvasComponent" && prop.caption.is_none() {
        canvas_field(&prop.name)
    } else {
        prop.caption.as_deref().unwrap_or_else(|| inspector_field(component, &prop.name))
    }
}

// Script and custom captions are supplied by the project and remain unchanged.
fn inspector_field<'a>(component: &str, name: &'a str) -> &'a str {
    match (component,name) {
        ("ClothComponent","WarpBend")=>return "经向弯曲倍率",
        ("ClothComponent","WeftBend")=>return "纬向弯曲倍率",
        ("ClothComponent","DiagonalBend")=>return "斜向弯曲倍率",
        (_,"LightingChannels")=>return "受光通道掩码",
        (_,"CastVolumetricShadow")=>return "体积雾投影",
        (_,"AffectTranslucent")=>return "影响半透明",
        (_,"VolumetricScattering")=>return "体积散射强度",
        (_,"CookieRotationSpeed")=>return "投影转速（度/秒）",
        (_,"CookieScale")=>return "投影缩放",
        (_,"CoatNormalMap")=>return "清漆法线贴图",
        (_,"CoatMaskMap")=>return "清漆磨损蒙版",
        (_,"CoatNormalStrength")=>return "清漆法线强度",
        (_,"CoatMaskStrength")=>return "清漆蒙版强度",
        ("MeshDistanceFieldComponent","FillInterior")=>return "填充封闭内部",
        ("MeshDistanceFieldComponent","Resolution")=>return "距离场分辨率",
        ("MeshDistanceFieldComponent","Margin")=>return "边界余量",
        _=>{}
    }
    match (component, name) {
        ("CanvasComponent", "ReferenceResolution") => "参考分辨率",
        ("CameraComponent", "FieldOfView") => "视野",
        ("CameraComponent", "NearPlane") => "近裁剪面",
        ("CameraComponent", "FarPlane") => "远裁剪面",
        ("CameraComponent", "Orthographic") => "正交投影",
        ("CameraComponent", "OrthographicSize") => "正交大小",
        ("CameraComponent", "Depth") => "深度",
        ("CameraComponent", "SolidBackground") => "纯色背景",
        ("CameraComponent", "IsMain") => "主摄像机",
        ("EnvironmentComponent", "FogTint") => "雾色叠加",
        ("LightComponent", "Kind") => "类型",
        ("LightComponent", "Color") => "颜色",
        ("AnimatorComponent", "Clip") => "默认片段",
        ("AnimatorComponent", "MovingClip") => "移动片段",
        ("AnimatorComponent", "JumpClip") => "腾空片段",
        ("AnimatorComponent", "Loop") => "循环",
        ("AnimatorComponent", "Speed") => "播放速度",
        ("AnimatorComponent", "FadeSeconds") => "混合时间 (秒)",
        ("LightComponent", "Intensity") => "强度",
        ("LightComponent", "Range") => "范围",
        ("LightComponent", "InnerAngle") => "内角",
        ("LightComponent", "OuterAngle") => "外角",
        ("LightComponent" | "MeshRendererComponent" | "PointLightComponent" | "SpotLightComponent", "CastShadows") => "投射阴影",
        ("ColliderComponent", "Shape") => "形状",
        ("ColliderComponent", "Size") => "大小",
        ("ColliderComponent", "Center") => "中心",
        ("ColliderComponent", "Trigger") => "触发器",
        ("ColliderComponent", "Static") => "静态",
        ("ColliderComponent", "Bounce") => "弹性",
        ("RigidBodyComponent", "Mass") => "质量",
        ("RigidBodyComponent", "Gravity") => "使用重力",
        ("RigidBodyComponent", "Drag") => "阻力",
        ("RigidBodyComponent", "Velocity") => "速度",
        ("CharacterComponent","Speed") => "移动速度",
        ("CharacterComponent","JumpSpeed") => "跳跃速度",
        ("CharacterComponent","FaceMovement") => "朝向移动方向",
        ("CameraFollowComponent","Target") => "跟随对象",
        ("CameraFollowComponent","Offset") => "跟随偏移",
        ("CameraFollowComponent","Smoothing") => "平滑系数",
        ("PickupComponent","Points") => "分值",
        ("PickupComponent","Collector") => "拾取者",
        ("VisualLogicComponent","Event") => "触发事件",
        ("VisualLogicComponent","Key") => "触发按键",
        ("VisualLogicComponent","Interval") => "间隔 (秒)",
        ("VisualLogicComponent","Action") => "执行动作",
        ("VisualLogicComponent","Target") => "目标对象",
        ("AudioSourceComponent","Bus") => "混音分组",
        ("AudioSourceComponent","Volume") => "音量",
        ("AudioSourceComponent","Spatial") => "空间音效",
        ("AudioSourceComponent","MinDistance") => "最小距离",
        ("AudioSourceComponent","MaxDistance") => "最大距离",
        ("AudioSourceComponent" | "VideoPlayerComponent","File") => "文件",
        ("AudioSourceComponent" | "VideoPlayerComponent","PlayOnStart") => "启动时播放",
        ("AudioSourceComponent" | "VideoPlayerComponent" | "ParticlesComponent","Loop") => "循环播放",
        ("ParticlesComponent","Rate") => "每秒发射量",
        ("ParticlesComponent","Lifetime") => "寿命 (秒)",
        ("ParticlesComponent","Speed") => "初始速度",
        ("ParticlesComponent","Size") => "粒子大小",
        ("PointLightComponent" | "SpotLightComponent","Intensity") => "强度",
        ("PointLightComponent" | "SpotLightComponent","Range") => "范围",
        ("PointLightComponent" | "SpotLightComponent","Color") => "颜色",
        ("SpotLightComponent","InnerAngle") => "内角",
        ("SpotLightComponent","OuterAngle") => "外角",
        ("ScriptComponent",_) => name,
        (_,"Enabled") => "启用",
        _ => name,
    }
}

#[derive(IntoElement)]
struct ScriptPreview(PathBuf);

impl RenderOnce for ScriptPreview {
    fn render(self, window: &mut Window, cx: &mut App) -> impl IntoElement {
        let path = self.0;
        let key = gpui::SharedString::from(format!("script-preview:{}", path.display()));
        // One bounded, read-only request per selection. A late result can only
        // update the original path's state and never replaces a different file.
        let preview = window.use_keyed_state(key, cx, |_, cx| {
            cx.spawn(async move |weak, cx| {
                let result = cx
                    .background_executor()
                    .spawn(async move {
                        use std::io::Read;
                        const LIMIT: u64 = 16 * 1024;
                        let mut bytes = Vec::new();
                        std::fs::File::open(path)?
                            .take(LIMIT + 1)
                            .read_to_end(&mut bytes)?;
                        let mut text = String::from_utf8_lossy(&bytes)
                            .trim_start_matches('\u{feff}')
                            .replace('\t', "    ")
                            .replace("\r\n", "\n");
                        if bytes.len() as u64 > LIMIT {
                            text.push_str("\n…");
                        }
                        Ok::<_, std::io::Error>(text)
                    })
                    .await;
                let _ = weak.update(cx, |text, cx| {
                    *text =
                        gpui::SharedString::from(result.unwrap_or_else(|_| "无法读取脚本".into()));
                    cx.notify();
                });
            })
            .detach();
            gpui::SharedString::from("正在读取脚本…")
        });
        div()
            .id(("source", preview.entity_id()))
            .flex_1()
            .min_h_0()
            .overflow_scroll()
            .bg(rgb(BLACK))
            .p_2()
            .font_family("Consolas")
            .text_color(rgb(TEXT))
            .whitespace_nowrap()
            .child(preview.read(cx).clone())
    }
}

// The bridge sends one property per axis. Keep their original indices for editing.
fn vector_fields(fields: &[document::Property]) -> Option<(&str, &'static [&'static str])> {
    let (name, first) = fields.first()?.name.rsplit_once('.')?;
    let suffixes = match first {
        "X" => ["X", "Y", "Z", "W"],
        "x" => ["x", "y", "z", "w"],
        _ => return None,
    };
    let count = fields
        .iter()
        .zip(suffixes)
        .enumerate()
        .take_while(|(i, (p, axis))| {
            p.name.rsplit_once('.') == Some((name, *axis))
                && p.kind == "float"
                && p.value.is_string()
                && p.range.is_none()
                && p.options.is_none()
                && p.caption.is_none()
                && (*i == 0 || p.header.is_none())
        })
        .count();
    let axes: &'static [&str] = &["X", "Y", "Z", "W"];
    (count >= 2).then_some((name, &axes[..count]))
}

#[test]
fn details_search_matches_component_captions_and_preserves_vector_indices() {
    let fields: Vec<document::Property> = ["Enabled", "Mass", "Velocity.X", "Velocity.Y", "Velocity.Z"]
        .iter()
        .map(|name| serde_json::from_value(json!({"name":name,"value":"0","type":"float"})).unwrap())
        .collect();
    let search = |query: &str| {
        let filter = DetailFilter::new(query).component("RigidBodyComponent", "Rigidbody", "RigidBody");
        detail_rows("RigidBodyComponent", &fields, &filter)
    };
    assert_eq!(search(" 刚体  ").len(), 2);
    assert_eq!(search("rigid 质量")[0].index, 1);
    for term in ["速度", "刚体 VeLOCiTy.Z", "rigidbodycomponent velocity"] {
        let rows = search(term);
        assert_eq!(rows.len(), 1);
        assert_eq!(rows[0].index, 2);
        assert_eq!(rows[0].vector, Some(("Velocity", &["X", "Y", "Z"][..])));
    }
    assert!(search("质量 速度").is_empty());
}

#[test]
fn sky_search_finds_the_environment_and_preserves_field_names() {
    let fields: Vec<document::Property> = serde_json::from_value(json!([
        {"name":"SkyBrightness","type":"float","value":"1","caption":"天空亮度"},
        {"name":"SkyRotation","type":"float","value":"0","caption":"天空旋转"},
        {"name":"FogTint.X","type":"float","value":"1"},
        {"name":"FogTint.Y","type":"float","value":"1"},
        {"name":"FogTint.Z","type":"float","value":"1"}
    ])).unwrap();
    let search = |query: &str| {
        let filter = DetailFilter::new(query).component("EnvironmentComponent", "场景环境  Environment", "Environment");
        detail_rows("EnvironmentComponent", &fields, &filter)
    };
    for term in ["天空盒", "天空", "Skybox", "全景图", "HDRI", "场景环境"] {
        assert_eq!(search(term).len(), 3);
    }
    for term in ["天空盒 亮度", "Environment 天空亮度", "Skybox SkyBrightness"] {
        let rows = search(term);
        assert_eq!(rows.len(), 1);
        assert_eq!(rows[0].index, 0);
    }
    let rows = search("环境 雾色");
    assert_eq!(rows.len(), 1);
    assert_eq!(rows[0].vector, Some(("FogTint", &["X", "Y", "Z"][..])));
}

#[test]
fn details_search_retains_script_header_when_first_field_is_hidden() {
    let fields: Vec<document::Property> = serde_json::from_value(json!([
        {"name":"speed","type":"float","value":"1","header":"移动设置"},
        {"name":"sprint","type":"float","value":"2","caption":"冲刺倍率"},
        {"name":"mode","type":"int","value":"1","header":"输入"}
    ])).unwrap();
    let search = |query: &str| {
        let filter = DetailFilter::new(query).component("ScriptComponent", "Player (Script)", "Player");
        detail_rows("ScriptComponent", &fields, &filter)
    };
    assert_eq!(search("脚本 移动").len(), 2);
    for term in ["Player 冲刺", "sprint", "移动 倍率"] {
        let rows = search(term);
        assert_eq!(rows.len(), 1);
        assert_eq!(rows[0].index, 1);
        assert_eq!(rows[0].header, Some("移动设置"));
    }
    assert!(search("输入 倍率").is_empty());
}

#[test]
fn vectors_only_group_related_float_fields() {
    let mut fields: Vec<document::Property> =
        ["Center.X", "Center.Y", "Center.Z", "Size.X", "Size.Y"]
            .iter()
            .map(|n| serde_json::from_value(json!({"name":n,"value":"0","type":"float"})).unwrap())
            .collect();
    assert_eq!(
        vector_fields(&fields),
        Some(("Center", &["X", "Y", "Z"][..]))
    );
    assert_eq!(vector_fields(&fields[3..]), Some(("Size", &["X", "Y"][..])));
    assert!(vector_fields(&fields[1..]).is_none());
    fields[1].header = Some("Independent".into());
    assert!(vector_fields(&fields).is_none());
}

#[path = "panels.rs"]
mod panels;
