use super::*;
use std::{cell::Cell, rc::Rc};

const BUTTON: u32 = 0x303030;

pub(super) fn group() -> Div {
    row()
        .h(px(28.))
        .flex_none()
        .gap(px(1.))
        .rounded(px(3.))
        .border_1()
        .border_color(rgb(EDGE))
        .bg(rgb(EDGE))
        .overflow_hidden()
}

pub(super) fn menu(
    caption: &'static str,
    kind: Menu,
    active: bool,
    cx: &mut Context<Studio>,
) -> Div {
    let anchor = Rc::new(Cell::new(None));
    let bounds = anchor.clone();
    // A native popup can overlap the renderer's child HWND. Measure its trigger
    // each frame so it stays directly below the button after a resize or DPI change.
    div()
        .flex_none()
        .h_full()
        .on_children_prepainted(move |buttons, _, _| {
            bounds.set(buttons.first().map(Bounds::bottom_left));
        })
        .child(
            row()
                .h_full()
                .id(("toolbar-menu", kind as usize))
                .gap(px(6.))
                .cursor_pointer()
                .when(active, |b| b.bg(rgb(CURRENT)))
                .hover(|b| b.bg(rgb(HOVER)))
                .map(|b| match kind {
                    Menu::Layout => b
                        .bg(rgb(BUTTON))
                        .px(px(8.))
                        .child(icon("layout", SOFT, 16.))
                        .child(label(caption, TEXT))
                        .child(icon("down", TEXT, 10.)),
                    Menu::ViewOptions => b.px(px(4.)).child(icon("dots", TEXT, 13.)),
                    Menu::SnapSteps => b.px(px(4.)).bg(rgb(BUTTON)).hover(|b| b.bg(rgb(HOVER)))
                        .child(icon("down", SOFT, 10.))
                        .tooltip(|_, cx| cx.new(|_| Hint("移动、旋转和缩放的吸附步长")).into()),
                    Menu::ViewCamera | Menu::ViewShading | Menu::ViewShow | Menu::ViewComposition => {
                        let (symbol, color, tip) = match kind {
                            Menu::ViewCamera => ("camera", TEXT, "视角、场景摄像机与垂直视场角"),
                            Menu::ViewShading => ("light", GOLD, "光照、线框、无光照与世界法线"),
                            Menu::ViewShow => ("eye", TEXT, "显示选项与纯净视图    Shift+G"),
                            _ => ("framing", TEXT, "构图辅助线、画幅与安全框"),
                        };
                        b.bg(rgb(BUTTON)).hover(|b| b.bg(rgb(HOVER)))
                            .px(px(6.)).gap(px(4.))
                            .child(icon(symbol, color, 15.))
                            .when(!caption.is_empty(), |b| b.child(label(caption, TEXT)))
                            .child(icon("down", SOFT, 9.))
                            .tooltip(move |_, cx| cx.new(|_| Hint(tip)).into())
                    }
                    Menu::Device | Menu::Zoom => b.px(px(7.)).gap(px(5.))
                        .bg(rgb(BUTTON)).hover(|b| b.bg(rgb(HOVER)))
                        .child(label(caption, TEXT)).child(icon("down", SOFT, 10.)),
                    Menu::CameraSpeed => b.px(px(7.)).gap(px(4.))
                        .child(icon("speed", SOFT, 16.))
                        .child(label(caption, TEXT))
                        .child(icon("down", SOFT, 10.))
                        .tooltip(|_, cx| cx.new(|_| Hint("相机飞行速度，按住右键用 WASD 和 Q / E 移动")).into()),
                    _ => b.px(px(7.)).child(label(caption, TEXT)),
                })
                // Clicking outside the open component picker already dismisses it.
                .when(!active, |b| {
                    b.on_click(cx.listener(move |s, _, w, cx| {
                        s.act_at(Action::Menu(kind), anchor.get(), w, cx);
                    }))
                }),
        )
}

pub(super) fn control(
    symbol: &'static str,
    text: &'static str,
    action: Action,
    active: bool,
    enabled: bool,
    cx: &mut Context<Studio>,
) -> AnyElement {
    let transport = matches!(action, Action::Play | Action::Pause | Action::Step);
    let color = match symbol {
        _ if !enabled => 0x757575,
        "play" | "plus" => GREEN,
        "stop" => RED,
        "animation" => 0xc1a3ff,
        "light" => GOLD,
        _ if active => 0xffffff,
        _ => TEXT,
    };
    let tip = match action {
        Action::Search => "搜索大纲    Ctrl+F",
        Action::AnimationController => "打开选中或关联的动画控制器，未关联时新建状态机",
        Action::Dialog(commands::DialogPage::Build) => "构建设置与导出    Ctrl+Shift+B",
        _ => hint(action, text, active),
    };
    row()
        .id(if symbol.is_empty() { text } else { symbol })
        .h_full()
        .min_w(px(if transport { 36. } else { 27. }))
        .flex_none()
        .justify_center()
        .px(px(if text.is_empty() { 5. } else { 7. }))
        .gap(px(4.))
        .bg(rgb(if active && symbol != "stop" { CURRENT } else if transport { BLACK } else { BUTTON }))
        .tooltip(move |_, cx| cx.new(|_| Hint(tip)).into())
        .when(enabled, |b| {
            b.cursor_pointer().hover(|b| b.bg(rgb(if active { ACTIVE } else { HOVER })))
                .active(|b| b.bg(rgb(BLACK)))
                .on_click(cx.listener(move |s, _, w, cx| s.act(action, w, cx)))
        })
        .when(!symbol.is_empty(), |b| match symbol {
            "logo" => b.child(logo(15.)),
            _ if transport => b.child(transport_icon(symbol, color)),
            _ => b.child(icon(symbol, color, 16.)),
        })
        .when(!text.is_empty(), |b| b.child(label(text, color)))
        .into_any_element()
}

fn transport_icon(symbol: &str, color: u32) -> impl IntoElement + use<> {
    let path = match symbol {
        "pause" => "M4 3h3v10H4zM9 3h3v10H9z",
        "step" => "M3 3l8 5-8 5zM11 3h2v10h-2z",
        "stop" => "M3 3h10v10H3z",
        _ => "M4 2.5l9 5.5-9 5.5z",
    };
    let source = format!(
        r#"<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16"><path d="{path}"/></svg>"#
    );
    svg()
        .data(source.as_bytes())
        .size(px(19.))
        .flex_none()
        .text_color(rgb(color))
}
