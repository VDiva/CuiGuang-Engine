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
        filter: &DetailFilter,
        cx: &mut Context<Self>,
    ) -> Option<Div> {
        let prop = |name: &str| info.fields.iter().enumerate().find(|(_, p)| p.name == name);
        let read = |name: &str| {
            prop(name)
                .and_then(|(_, p)| p.value.as_str()?.parse::<f32>().ok())
                .unwrap_or(-1.)
        };
        let h = axis_preset(read("AnchorMin.X"), read("AnchorMax.X"));
        let v = axis_preset(read("AnchorMin.Y"), read("AnchorMax.Y"));
        let mut layout = column().flex_none().gap(px(2.)).pl(px(18.)).pr(px(7.));
        let label_width = self.axis_label_width();
        let anchored = ui && root_mode.is_none();
        let mut found = false;
        if matches!(root_mode, Some("ScreenSpaceOverlay" | "ScreenSpaceCamera"))
            && filter.matches(&["位置 尺寸 Position Size"])
        {
            found = true;
            layout =
                layout.child(label("位置和尺寸由画布模式与游戏视图决定", MUTED).text_size(px(11.)));
        }
        if self.doc.nodes[self.doc.id].can_edit_anchors
            && self.doc.group.is_empty()
            && filter.matches(&["锚点预设 Anchor Preset"])
        {
            found = true;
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
                    .h(px(26.))
                    .gap_1()
                    .child(label("锚点预设", TEXT).w(px(label_width)).flex_none())
                    .child(
                        row()
                            .h_full()
                            .flex_1()
                            .gap_2()
                            .px_2()
                            .rounded(px(2.))
                            .border_1()
                            .border_color(rgb(EDGE))
                            .cursor_pointer()
                            .bg(rgb(0x363636))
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
                            .when_some(checks::anchor_probe(self, x, y, cx), |r, entity| {
                                r.on_children_prepainted(move |children, w, _| {
                                    checks::align_top_right(entity.clone(), children[0], w);
                                })
                            })
                            .on_mouse_down(MouseButton::Left, cx.listener(move |s,e:&MouseDownEvent,w,cx|{
                                if !s.inspector_ready() { return; }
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
            let x = format!("{key}.X");
            if prop(&x).is_none()
                || !filter.matches(&[
                    title, &x, &format!("{key}.Y"),
                    if anchored && key == "AnchoredPosition" { "Position.Z" } else { "" },
                ])
            {
                continue;
            }
            found = true;
            let mut line = row()
                .h(px(22.))
                .gap_1()
                .child(label(title, TEXT).w(px(label_width)).flex_none());
            for axis in ["X", "Y"] {
                let Some((index, _)) = prop(&format!("{key}.{axis}")) else {
                    continue;
                };
                line = line.child(self.property_axis(component, index, axis, cx));
            }
            if anchored && key == "AnchoredPosition" {
                line = line.child(self.transform_axis(2, cx));
            }
            layout = layout.child(line);
        }
        if anchored {
            for (first, title, aliases) in [(3, "旋转", "Rotation X Y Z"), (6, "缩放", "Scale X Y Z")] {
                if !filter.matches(&[title, aliases]) {
                    continue;
                }
                found = true;
                let mut line = row()
                    .h(px(22.))
                    .gap_1()
                    .child(label(title, TEXT).w(px(label_width)).flex_none());
                for axis in first..first + 3 {
                    line = line.child(self.transform_axis(axis, cx));
                }
                layout = layout.child(line);
            }
        }
        found.then_some(layout)
    }
}

#[test]
fn anchors_distinguish_stretch_and_custom_intervals() {
    assert_eq!(axis_preset(0., 1.), Some(3));
    assert_eq!(axis_preset(0.5, 0.5), Some(1));
    assert_eq!(axis_preset(0., 0.8), None);
}
