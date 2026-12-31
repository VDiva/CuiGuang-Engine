use super::*;
use document::ComponentInfo;

fn axis_preset(min: f32, max: f32) -> Option<usize> {
    match (min, max) {
        (0., 0.) => Some(0),
        (0.5, 0.5) => Some(1),
        (1., 1.) => Some(2),
        (0., 1.) => Some(3),
        _ => None,
    }
}

fn preset_icon(horizontal: usize, vertical: usize) -> Div {
    let left = [0., 8., 16., 0.][horizontal];
    let top = [16., 8., 0., 0.][vertical];
    div()
        .relative()
        .size(px(22.))
        .border_1()
        .border_color(rgb(MUTED))
        .child(
            div()
                .absolute()
                .left(px(left))
                .top(px(top))
                .w(px(if horizontal == 3 { 20. } else { 4. }))
                .h(px(if vertical == 3 { 20. } else { 4. }))
                .bg(rgb(ACTIVE)),
        )
}

impl Studio {
    pub(super) fn rect_transform(
        &self,
        component: usize,
        info: &ComponentInfo,
        ui: bool,
        root_mode: Option<&str>,
        cx: &mut Context<Self>,
    ) -> Div {
        let prop = |name: &str| info.fields.iter().enumerate().find(|(_, p)| p.name == name);
        let read = |name: &str| {
            prop(name)
                .and_then(|(_, p)| p.value.as_str()?.parse::<f32>().ok())
                .unwrap_or(-1.)
        };
        let h = axis_preset(read("AnchorMin.X"), read("AnchorMax.X"));
        let v = axis_preset(read("AnchorMin.Y"), read("AnchorMax.Y"));
        let mut layout = column().flex_none().gap_1().px_3();
        let anchored = ui && root_mode.is_none();
        if matches!(root_mode, Some("ScreenSpaceOverlay" | "ScreenSpaceCamera")) {
            layout =
                layout.child(label("位置和尺寸由画布模式与游戏视图决定", MUTED).text_size(px(11.)));
        }
        if self.doc.nodes[self.doc.id].can_edit_anchors
            && self.doc.group.is_empty()
            && !self.session.playing
        {
            let current = h.zip(v);
            let expanded = self.session.anchor_picker;
            let caption = current
                .map(|(x, y)| {
                    format!(
                        "{} / {}",
                        ["左", "居中", "右", "拉伸"][x],
                        ["底部", "居中", "顶部", "拉伸"][y]
                    )
                })
                .unwrap_or_else(|| "自定义".into());
            layout = layout.child(
                row()
                    .h(px(30.))
                    .child(label("锚点预设", SOFT).w(px(72.)))
                    .child(
                        row()
                            .h_full()
                            .flex_1()
                            .gap_2()
                            .px_2()
                            .rounded(px(3.))
                            .cursor_pointer()
                            .bg(rgb(BLACK))
                            .hover(|r| r.bg(rgb(HOVER)))
                            .when_some(current, |r, (x, y)| r.child(preset_icon(x, y)))
                            .child(label(caption, TEXT).flex_1())
                            .child(icon(if expanded { "down" } else { "right" }, SOFT, 14.))
                            .on_mouse_down(
                                MouseButton::Left,
                                cx.listener(|s, _, _, cx| {
                                    s.session.text = None;
                                    s.entry = None;
                                    s.session.anchor_picker = !s.session.anchor_picker;
                                    cx.notify();
                                }),
                            ),
                    ),
            );
            if expanded {
                let mut grid = column().p_1().gap_1().bg(rgb(HEAD)).rounded(px(3.));
                let mut columns = row().gap_1().child(div().w(px(42.)));
                for title in ["左", "居中", "右", "拉伸"] {
                    columns =
                        columns.child(row().flex_1().justify_center().child(label(title, SOFT)));
                }
                grid = grid.child(columns);
                for (y, name) in [(2, "顶部"), (1, "居中"), (0, "底部"), (3, "拉伸")] {
                    let mut cells = row().gap_1().child(label(name, SOFT).w(px(42.)));
                    for x in 0..4 {
                        let active = current == Some((x, y));
                        cells=cells.child(row().justify_center().flex_1().h(px(31.)).rounded(px(3.))
                            .bg(rgb(if active { CURRENT } else { BLACK })).hover(|r|r.bg(rgb(HOVER)))
                            .cursor_pointer().child(preset_icon(x,y))
                            .when(x == 2 && y == 2 && self.check.as_ref().is_some_and(|test|test.stage==121), |r|{
                                let entity = cx.weak_entity();
                                r.on_children_prepainted(move |children,w,_|{
                                    checks::align_top_right(entity.clone(),children[0],w);
                                })
                            })
                            .on_mouse_down(MouseButton::Left, cx.listener(move |s,e:&MouseDownEvent,w,cx|{
                                if s.loading || s.saving || s.session.busy || s.session.playing { return; }
                                let bounds=s.viewport.bounds.get().size;
                                let dimension=|size:Pixels|(f32::from(size)*w.scale_factor()).round() as i32;
                                s.session.anchor_picker=false;
                                s.request(json!({"op":"anchorPreset","id":s.doc.id,"horizontal":x,"vertical":y,
                                    "width":dimension(bounds.width),"height":dimension(bounds.height),"reset":e.modifiers.alt}));
                                cx.notify();
                            })));
                    }
                    grid = grid.child(cells);
                }
                layout = layout.child(
                    grid.child(label("默认保持外观，按住 Alt 对齐到锚点", SOFT).text_size(px(11.))),
                );
            }
        }
        for (key, title) in [
            ("AnchoredPosition", "锚点位置"),
            (
                "SizeDelta",
                if root_mode == Some("WorldSpace") {
                    "画布尺寸"
                } else {
                    "尺寸增量"
                },
            ),
            ("Pivot", "轴心"),
            ("AnchorMin", "最小锚点"),
            ("AnchorMax", "最大锚点"),
        ] {
            if prop(&format!("{key}.X")).is_none() {
                continue;
            }
            let mut line = row()
                .h(px(23.))
                .gap_1()
                .child(label(title, SOFT).w(px(68.)));
            for (axis, color) in [("X", RED), ("Y", GREEN)] {
                let Some((index, field)) = prop(&format!("{key}.{axis}")) else {
                    continue;
                };
                let id = Field::Property(component, index);
                let editing = self.editing(id);
                let value = field.value.as_str().unwrap_or("");
                let content = if editing {
                    self.editor_field(cx)
                } else {
                    label(value, TEXT).flex_1().truncate()
                };
                line = line.child(
                    row()
                        .id(("rect-value", index))
                        .h_full()
                        .min_w_0()
                        .flex_1()
                        .px_1()
                        .gap_1()
                        .cursor_text()
                        .rounded(px(3.))
                        .bg(rgb(BLACK))
                        .border_1()
                        .border_color(rgb(if editing { ACTIVE } else { EDGE }))
                        .hover(|r| r.border_color(rgb(SOFT)))
                        .child(label(axis, color))
                        .child(content)
                        .on_mouse_down(
                            MouseButton::Left,
                            cx.listener(move |s, _, _, cx| {
                                if s.loading || s.saving || s.session.busy || s.session.playing {
                                    return;
                                }
                                let value = &s.doc.nodes[s.doc.id].properties[component].fields
                                    [index]
                                    .value;
                                s.begin_text(id, value.as_str().unwrap_or("").to_owned());
                                cx.notify();
                            }),
                        ),
                );
            }
            if anchored && key == "AnchoredPosition" {
                line = line.child(self.transform_axis(2, cx));
            }
            layout = layout.child(line);
        }
        if anchored {
            for (first, title) in [(3, "旋转"), (6, "缩放")] {
                let mut line = row()
                    .h(px(23.))
                    .gap_1()
                    .child(label(title, SOFT).w(px(68.)));
                for axis in first..first + 3 {
                    line = line.child(self.transform_axis(axis, cx));
                }
                layout = layout.child(line);
            }
        }
        layout
    }
}

#[test]
fn anchors_distinguish_stretch_and_custom_intervals() {
    assert_eq!(axis_preset(0., 1.), Some(3));
    assert_eq!(axis_preset(0.5, 0.5), Some(1));
    assert_eq!(axis_preset(0., 0.8), None);
}
