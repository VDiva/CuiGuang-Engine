use super::*;
use crate::world::{MODES, Mode, Param};

impl Studio {
    fn choose_world_line(&mut self, delete: bool, w: &Window) {
        let state = &self.session.world.snapshot;
        let entries = &state.line_items;
        let current = state.editing();
        let names = entries
            .iter()
            .map(|l| {
                let prefix = if Some(l.id) == current {
                    "正在编辑   "
                } else {
                    ""
                };
                let detail = match l.tool.as_str() {
                    "river" => format!("宽 {:.2}   流速 {:.2}", l.width, l.speed),
                    "fence" => format!("高 {:.2}", l.width),
                    "patrol" => format!("速度 {:.2}", l.speed),
                    _ => format!("宽 {:.2}", l.width),
                };
                format!("{}{}    {}", prefix, l.title(), detail)
            })
            .collect::<Vec<_>>();
        let Some(index) = commands::choose(names.iter().map(String::as_str), w) else {
            return;
        };
        let Some(line) = entries.get(index) else {
            return;
        };
        if delete {
            let draft = if self.session.world.draft() {
                "\n当前尚未提交的控制点修改将被丢弃。"
            } else {
                ""
            };
            if commands::confirm(
                w,
                &format!("删除「{}」？可用 Ctrl+Z 撤销删除。{}", line.title(), draft),
            ) {
                self.world_phase("deleteLine", Some(line.id));
            }
        } else if current != Some(line.id) && self.confirm_world_change(w) {
            self.world_phase("editLine", Some(line.id));
        }
    }

    pub(super) fn world_tools(&self, mode: Mode, cx: &mut Context<Self>) -> Div {
        let world = &self.session.world;
        let state = &world.snapshot;
        let (brush, _, _) = world.brush(mode);
        let temporary = state.id.unwrap_or(-1) < 0;
        let caption = if temporary {
            "新草图（首笔后创建）".to_string()
        } else if state.name.is_empty() {
            "当前草图".into()
        } else {
            state.name.clone()
        };

        let title = row()
            .h(px(30.))
            .flex_none()
            .bg(rgb(BLACK))
            .child(panel_title(
                mode.icon(),
                mode.title(),
                layout::Panel::Details,
                cx,
            ))
            .child(div().flex_1())
            .child(button(
                "close",
                "返回选择",
                Action::Tool(Tool::Move),
                false,
                cx,
            ));

        let mut tabs = row()
            .h(px(36.))
            .px(px(6.))
            .gap(px(2.))
            .flex_none()
            .bg(rgb(PANEL));
        for kind in MODES {
            let selected = mode == kind;
            tabs = tabs.child(
                row()
                    .id(("world-mode", kind as usize))
                    .flex_1()
                    .h(px(26.))
                    .justify_center()
                    .gap(px(4.))
                    .rounded(px(3.))
                    .cursor_pointer()
                    .bg(rgb(if selected { CURRENT } else { HEAD }))
                    .when(!selected, |b| b.hover(|b| b.bg(rgb(HOVER))))
                    .child(icon(kind.icon(), if selected { TEXT } else { SOFT }, 15.))
                    .child(label(kind.caption(), TEXT).font_weight(FontWeight::SEMIBOLD))
                    .on_click(cx.listener(move |s, _, w, cx| {
                        if !selected {
                            s.act(Action::World(kind), w, cx);
                        }
                    })),
            );
        }

        let target = row()
            .h(px(27.))
            .gap(px(5.))
            .flex_none()
            .child(
                row()
                    .id("world-roots")
                    .flex_1()
                    .min_w_0()
                    .h_full()
                    .border_1()
                    .border_color(rgb(EDGE))
                    .rounded(px(3.))
                    .bg(rgb(BLACK))
                    .px(px(6.))
                    .gap(px(4.))
                    .cursor_pointer()
                    .hover(|b| b.bg(rgb(HOVER)))
                    .tooltip(|_, cx| cx.new(|_| Hint("选择场景中的草图")).into())
                    .child(icon("layers", if temporary { GOLD } else { BLUE }, 14.))
                    .child(label(caption, TEXT).flex_1().truncate())
                    .child(icon("down", SOFT, 10.))
                    .on_click(cx.listener(|s, _, w, cx| {
                        let roots = &s.session.world.snapshot.roots;
                        if roots.is_empty() {
                            s.status = "场景中还没有草图，可在主视口画下第一笔。".into();
                        } else {
                            let names = roots
                                .iter()
                                .map(|r| format!("{}    #{}", r.name.replace('&', "&&"), r.id))
                                .collect::<Vec<_>>();
                            if let Some(i) = commands::choose(names.iter().map(String::as_str), w)
                                && let Some(root) = roots.get(i)
                                && (Some(root.id as i64) == s.session.world.snapshot.id
                                    || s.confirm_world_change(w))
                            {
                                s.world_phase("activate", Some(root.id));
                            }
                        }
                        cx.notify();
                    })),
            )
            .child(
                row()
                    .id("world-new")
                    .h_full()
                    .rounded(px(3.))
                    .cursor_pointer()
                    .gap(px(3.))
                    .px(px(7.))
                    .bg(rgb(HEAD))
                    .hover(|b| b.bg(rgb(HOVER)))
                    .child(icon("plus", GREEN, 14.))
                    .child(label("新草图", TEXT))
                    .on_click(cx.listener(|s, _, w, cx| {
                        if s.confirm_world_change(w) {
                            s.world_phase("new", None);
                        }
                        cx.notify();
                    })),
            );

        let mut body = column()
            .gap(px(6.))
            .px(px(9.))
            .pt(px(3.))
            .pb(px(12.))
            .child(target);
        let editing = state.editing().is_some();
        if mode == Mode::Spline && !state.line_items.is_empty() {
            let caption = state
                .line_items
                .iter()
                .find(|l| Some(l.id) == state.editing())
                .map(|l| format!("编辑中   {}", l.title()))
                .unwrap_or_else(|| format!("编辑已有路径   ({})", state.line_items.len()));
            body = body.child(
                row()
                    .h(px(26.))
                    .flex_none()
                    .gap(px(5.))
                    .child(
                        row()
                            .id("edit-world-line")
                            .h_full()
                            .flex_1()
                            .min_w_0()
                            .rounded(px(3.))
                            .px(px(7.))
                            .gap(px(4.))
                            .bg(rgb(if editing { CURRENT } else { BLACK }))
                            .cursor_pointer()
                            .hover(|b| b.bg(rgb(HOVER)))
                            .child(icon("spline", if editing { TEXT } else { BLUE }, 14.))
                            .child(label(caption, TEXT).flex_1().truncate())
                            .child(icon("down", SOFT, 10.))
                            .on_click(cx.listener(|s, _, w, _| s.choose_world_line(false, w))),
                    )
                    .child(
                        row()
                            .id("delete-world-line")
                            .h_full()
                            .rounded(px(3.))
                            .px(px(6.))
                            .gap(px(4.))
                            .bg(rgb(HEAD))
                            .cursor_pointer()
                            .hover(|b| b.bg(rgb(HOVER)))
                            .child(icon("trash", RED, 13.))
                            .child(label("删除…", TEXT))
                            .on_click(cx.listener(|s, _, w, _| s.choose_world_line(true, w))),
                    ),
            );
        }
        let count = match mode {
            Mode::Terrain => "笔刷".into(),
            Mode::Foliage => format!("{} 株", state.plants),
            Mode::Spline => format!("{} 条 · {} 个控制点", state.lines, state.points),
            Mode::Blocks => format!("{} 个白盒", state.blocks),
        };
        body = body.child(
            row()
                .h(px(21.))
                .flex_none()
                .child(label("工具", SOFT).font_weight(FontWeight::SEMIBOLD))
                .child(div().flex_1())
                .child(label(count, MUTED).text_size(px(11.))),
        );
        let cols = match mode {
            Mode::Blocks => 3,
            Mode::Foliage => 3,
            _ => 4,
        };
        for (r, tools) in mode.tools().chunks(cols).enumerate() {
            let mut line = row().h(px(40.)).gap(px(3.)).flex_none();
            for (i, &(key, caption, symbol)) in tools.iter().enumerate() {
                let index = r * cols + i;
                let selected = key == brush;
                let color = match key {
                    "turf" | "fir" | "grass" => 0x8bc883,
                    "sand" => 0xe6bf83,
                    "stone" => 0xb9ac9e,
                    "river" => 0x8bc8ff,
                    "erase" => 0xf6a69a,
                    _ => {
                        if selected {
                            0xffffff
                        } else {
                            SOFT
                        }
                    }
                };
                line = line.child(
                    column()
                        .id(("world-tool", index))
                        .h_full()
                        .flex_1()
                        .min_w_0()
                        .justify_center()
                        .items_center()
                        .rounded(px(3.))
                        .cursor_pointer()
                        .border_1()
                        .border_color(rgb(if selected { ACTIVE } else { EDGE }))
                        .bg(rgb(if selected { CURRENT } else { HEAD }))
                        .when(!selected, |b| b.hover(|b| b.bg(rgb(HOVER))))
                        .child(icon(symbol, color, 16.))
                        .child(label(caption, TEXT).text_size(px(11.)))
                        .on_click(cx.listener(move |s, _, _, cx| {
                            s.session.world.choose(mode, index);
                            cx.notify();
                        })),
                );
            }
            for _ in tools.len()..cols {
                line = line.child(div().flex_1());
            }
            body = body.child(line);
        }
        if mode == Mode::Spline {
            let mut controls = row().flex_none().h(px(26.)).gap(px(4.));
            for (phase, name, symbol, enabled) in [
                ("back", "撤回点", "undo", state.points > 0),
                (
                    "finish",
                    if editing {
                        "应用修改"
                    } else {
                        "完成路径"
                    },
                    "check",
                    state.points >= 2,
                ),
                ("cancel", "取消", "close", world.draft()),
            ] {
                controls = controls.child(
                    row()
                        .id(phase)
                        .h_full()
                        .flex_1()
                        .justify_center()
                        .rounded(px(3.))
                        .gap(px(3.))
                        .bg(rgb(if enabled && phase == "finish" {
                            CURRENT
                        } else {
                            HEAD
                        }))
                        .child(icon(symbol, if enabled { TEXT } else { MUTED }, 13.))
                        .child(label(name, if enabled { TEXT } else { MUTED }))
                        .when(enabled, |b| {
                            b.cursor_pointer()
                                .hover(|b| b.bg(rgb(HOVER)))
                                .on_click(cx.listener(move |s, _, _, _| s.world_phase(phase, None)))
                        }),
                );
            }
            body = body.child(controls);
        }
        let parameters = world.parameters(mode);
        if !parameters.is_empty() {
            body = body.child(
                row()
                    .h(px(22.))
                    .flex_none()
                    .child(label("参数", SOFT).font_weight(FontWeight::SEMIBOLD))
                    .child(div().flex_1())
                    .child(
                        row()
                            .id("world-restore")
                            .cursor_pointer()
                            .gap(px(3.))
                            .px(px(4.))
                            .hover(|b| b.bg(rgb(HOVER)))
                            .rounded(px(2.))
                            .child(icon("reset", MUTED, 12.))
                            .child(label("重置", SOFT).text_size(px(11.)))
                            .on_click(cx.listener(move |s, _, _, cx| {
                                for p in parameters {
                                    s.session.world.reset(*p);
                                }
                                cx.notify();
                            })),
                    ),
            );
            for &p in parameters {
                body = body.child(self.world_setting(mode, p, cx));
            }
        }
        let (a, b) = match (mode, brush) {
            (Mode::Terrain, "raise" | "lower") => (
                "左键拖动雕刻，Shift 反向。",
                "[ 和 ] 调整半径，Ctrl+Z 撤销整笔。",
            ),
            (Mode::Terrain, "level") => ("左键拖动，将地形调整至目标高度。", "[ 和 ] 调整半径。"),
            (Mode::Terrain, _) => ("左键拖动绘制，强度控制混合量。", "[ 和 ] 调整半径。"),
            (Mode::Foliage, _) => ("左键拖动种植，Shift 擦除。", "[ 和 ] 调整半径。"),
            (Mode::Spline, _) if editing => (
                "拖动控制点调整路径，单击地面追加点。",
                "Enter 替换原路径，Esc 取消并保留原样。",
            ),
            (Mode::Spline, _) => (
                "单击添加点，拖动调整未完成的点。",
                "Enter 完成，Backspace 撤回，Esc 取消。",
            ),
            (Mode::Blocks, "erase") => ("单击白盒移除它。", "Ctrl+Z 撤销。"),
            (Mode::Blocks, _) => ("单击放置，Shift 擦除。", "Ctrl 临时吸附，Ctrl+Z 撤销。"),
        };
        body = body.child(
            column()
                .flex_none()
                .gap(px(2.))
                .rounded(px(4.))
                .p(px(7.))
                .bg(rgb(0x1b1b1b))
                .child(label(a, SOFT).text_size(px(11.)))
                .child(label(b, SOFT).text_size(px(11.)))
                .child(label("右键导航    Alt + 左键环绕    F 聚焦", MUTED).text_size(px(11.))),
        );
        column()
            .flex_1()
            .min_h_0()
            .bg(rgb(PANEL))
            .child(title)
            .child(tabs)
            .child(
                column()
                    .id(("world-panel", mode as usize))
                    .flex_1()
                    .min_h_0()
                    .overflow_y_scroll()
                    .child(body.flex_none()),
            )
    }

    fn world_setting(&self, mode: Mode, p: Param, cx: &mut Context<Self>) -> Div {
        let world = &self.session.world;
        let symbol = world.brush(mode).0;
        let caption = match (mode, symbol, p) {
            (Mode::Spline, "fence", Param::Width) => "高度",
            (Mode::Spline, "river", Param::Speed) => "流速",
            _ => p.label(),
        };
        let rect = std::rc::Rc::new(std::cell::Cell::new(Bounds::<Pixels>::default()));
        let measure = rect.clone();
        let increment = |up: bool| {
            row()
                .id(("world-step", p as usize * 2 + up as usize))
                .h_full()
                .w(px(23.))
                .justify_center()
                .cursor_pointer()
                .rounded(px(3.))
                .bg(rgb(HEAD))
                .hover(|b| b.bg(rgb(HOVER)))
                .child(label(if up { "+" } else { "−" }, SOFT))
                .on_mouse_down(
                    MouseButton::Left,
                    cx.listener(move |s, _, _, cx| {
                        s.session.world.nudge(p, if up { 1. } else { -1. });
                        cx.notify();
                    }),
                )
        };
        row()
            .h(px(24.))
            .gap(px(3.))
            .flex_none()
            .child(label(caption, SOFT).w(px(55.)).flex_none())
            .child(increment(false))
            .child(
                div()
                    .flex_1()
                    .h_full()
                    .min_w_0()
                    .on_children_prepainted(move |children, _, _| {
                        if let Some(b) = children.first() {
                            measure.set(*b);
                        }
                    })
                    .child(
                        row()
                            .id(("world-value", p as usize))
                            .size_full()
                            .relative()
                            .justify_center()
                            .cursor(CursorStyle::ResizeLeftRight)
                            .rounded(px(3.))
                            .bg(rgb(BLACK))
                            .overflow_hidden()
                            .tooltip(|_, cx| {
                                cx.new(|_| Hint("水平拖动调节，双击恢复默认值")).into()
                            })
                            .child(
                                div()
                                    .absolute()
                                    .left_0()
                                    .top_0()
                                    .h_full()
                                    .w(gpui::relative(world.fraction(p)))
                                    .bg(rgb(0x244c70)),
                            )
                            .child(
                                div()
                                    .absolute()
                                    .left_0()
                                    .bottom_0()
                                    .h(px(2.))
                                    .w(gpui::relative(world.fraction(p)))
                                    .bg(rgb(ACTIVE)),
                            )
                            .child(
                                label(world.label(p), TEXT)
                                    .relative()
                                    .font_weight(FontWeight::SEMIBOLD),
                            )
                            .on_mouse_down(
                                MouseButton::Left,
                                cx.listener(move |s, e: &MouseDownEvent, _, cx| {
                                    cx.stop_propagation();
                                    if e.click_count == 2 {
                                        s.session.world.reset(p);
                                    } else {
                                        s.session.world.start_track(p, rect.get(), e.position.x);
                                    }
                                    cx.notify();
                                }),
                            ),
                    ),
            )
            .child(increment(true))
    }
}
