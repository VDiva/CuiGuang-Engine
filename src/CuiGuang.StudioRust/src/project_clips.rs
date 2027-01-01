use super::*;

// Insert virtual children without changing any file IDs. Both the single
// tree and the filtered thumbnail grid use the same layout and hit testing.
#[derive(Default)]
pub(super) struct ClipRows(Vec<Branch>);

struct Branch {
    source: usize,
    display: usize,
    clips: usize,
}

impl ClipRows {
    fn new(items: impl Iterator<Item = (usize, usize)>) -> Self {
        let mut branches: Vec<_> = items
            .map(|(source, clips)| Branch {
                source,
                clips,
                display: source,
            })
            .collect();
        branches.sort_unstable_by_key(|b| b.source);
        let mut offset = 0;
        for branch in &mut branches {
            branch.display += offset;
            // Empty / pending / failed models have a single status row.
            offset += branch.clips.max(1);
        }
        Self(branches)
    }

    pub(super) fn display(&self, source: usize, clip: Option<usize>) -> usize {
        let end = self.0.partition_point(|b| b.source <= source);
        let Some(b) = self.0[..end].last() else {
            return source;
        };
        if b.source == source {
            return b.display + clip.filter(|&i| i < b.clips).map_or(0, |i| i + 1);
        }
        source + (b.display - b.source) + b.clips.max(1)
    }

    pub(super) fn resolve(&self, display: usize) -> (usize, Option<usize>) {
        let end = self.0.partition_point(|b| b.display < display);
        let Some(b) = self.0[..end].last() else {
            return (display, None);
        };
        let distance = display - b.display;
        if distance <= b.clips.max(1) {
            (b.source, Some(distance - 1))
        } else {
            (b.source + distance - b.clips.max(1), None)
        }
    }

    // Status messages are visible but are not selectable with arrow keys.
    pub(super) fn step(&self, pos: usize, shift: isize, len: usize) -> (usize, Option<usize>) {
        let next = pos
            .saturating_add_signed(shift)
            .min(self.display(len, None) - 1);
        let (source, clip) = self.resolve(next);
        if clip.is_some() && self.display(source, clip) != next {
            if shift < 0 || source + 1 == len {
                (source, None)
            } else {
                (source + 1, None)
            }
        } else {
            (source, clip)
        }
    }
}

impl Studio {
    pub(super) fn clip_rows(&self, hits: Option<&[usize]>) -> ClipRows {
        let a = &self.session.assets;
        if a.embedded || hits.is_none() && !a.single_tree() {
            return ClipRows::default();
        }
        ClipRows::new(a.tree.expanded_models.iter().filter_map(|(path, &slot)| {
            let source = match hits {
                Some(hits) => hits.binary_search(&slot).ok()?,
                None => slot,
            };
            Some((source, self.model_part_count(path)))
        }))
    }

    pub(super) fn pick_asset_row(&mut self, file: usize, clip: Option<usize>) {
        let a = &mut self.session.assets;
        let Some(entry) = a.entries().get(file) else {
            return;
        };
        if a.single_tree()
            && let Some(parent) = entry.path.parent()
        {
            a.folder = parent.to_owned();
        }
        self.select_asset(Some(file));
        if let Some(clip) = clip
            && self.session.selected_asset == Some(file)
        {
            self.select_model_part(clip);
        }
    }

    pub(super) fn fold_model(&mut self, file: usize, expanded: bool) {
        // Opening the branch of the current model must not reset the
        // inspector tab or pause a clip already being previewed there.
        if self.session.selected_asset != Some(file)
            || (expanded && self.selected_model_part().is_some())
        {
            self.pick_asset_row(file, None);
        }
        if self.session.selected_asset == Some(file) {
            self.session.assets.toggle_model(file);
        }
    }

    pub(super) fn model_arrow(
        &self,
        file: usize,
        expanded: bool,
        list: bool,
        indent: f32,
        cx: &mut Context<Self>,
    ) -> impl IntoElement + use<> {
        row()
            .id(("model-arrow", file))
            .absolute()
            .top(px(if list { 0. } else { 3. }))
            .left(px(if list { indent - 18. } else { 3. }))
            .w(px(18.))
            .h(px(if list { ROW } else { 18. }))
            .justify_center()
            .rounded(px(3.))
            .cursor_pointer()
            .when(!list, |b| b.bg(rgb(PANEL)))
            .hover(|b| b.bg(rgb(ACTIVE)))
            .child(icon(if expanded { "down" } else { "right" }, TEXT, 12.))
            .tooltip(move |_, cx| {
                cx.new(|_| {
                    Hint(if expanded {
                        "收起模型子资源"
                    } else {
                        "展开动作、网格、材质、表情和骨骼"
                    })
                })
                .into()
            })
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(move |s, _, _, cx| {
                    cx.stop_propagation();
                    s.fold_model(file, expanded);
                    cx.notify();
                }),
            )
    }

    pub(super) fn clip_item(
        &self,
        file: usize,
        index: usize,
        list: bool,
        size: f32,
        indent: f32,
        cx: &mut Context<Self>,
    ) -> AnyElement {
        let a = &self.session.assets;
        let entry = &a.entries()[file];
        let info = self.session.models.info(&entry.path);
        let part = info.and_then(|i| i.part(index));
        let clip = info.and_then(|i| i.details.clips.get(index));
        let selected = part.is_some()
            && self.session.selected_asset == Some(file)
            && self.selected_model_part() == Some(index);
        let (name, details, tip, accent, symbol) = if let Some(clip) = clip {
            let time = format!("{:.2} 秒", clip.duration);
            let tip = format!(
                "{}  /  {}\n动画片段 · {time} · 单击预览与裁剪，拖到同模型实例切换，拖到空地创建带动作的模型",
                entry.display_name(),
                clip.name
            );
            (clip.name.clone(), time, tip, 0xe885b2, "play")
        } else if let Some(part) = &part {
            let (label, hint, color, icon) = match part.kind {
                "mesh" => (
                    "网格",
                    "拖入视口创建独立静态网格，或拖到对象上作为子对象",
                    BLUE,
                    "wire",
                ),
                "material" => (
                    "材质",
                    "拖到视口中的部位替换一个槽，拖到层级对象替换全部槽",
                    GREEN,
                    "sphere",
                ),
                "shape" => (
                    "表情",
                    "单击查看 BlendShape 名称和关联网格",
                    0xd3a1ff,
                    "eye",
                ),
                _ => (
                    "骨骼",
                    "拖到同一模型实例上创建随动画更新的骨骼挂点",
                    GOLD,
                    "animation",
                ),
            };
            let tip = format!(
                "{}  /  {}\n{label} · {hint}",
                entry.display_name(),
                part.name
            );
            (part.name.clone(), label.into(), tip, color, icon)
        } else {
            let error = self.model_load_error(&entry.path);
            let title = if error.is_some() {
                "读取失败"
            } else if info.is_none() {
                "正在读取…"
            } else {
                "无模型子资源"
            };
            (
                title.into(),
                String::new(),
                error.unwrap_or(title).to_owned(),
                MUTED,
                "animation",
            )
        };
        let color = if part.is_some() { TEXT } else { MUTED };
        let body = if list {
            row()
                .w_full()
                .h(px(ROW))
                .pl(px(indent))
                .pr(px(9.))
                .gap(px(6.))
                .child(div().h_full().w(px(1.)).bg(rgb(HOVER)))
                .child(icon(symbol, accent, 13.))
                .child(label(name, color).flex_1().truncate())
                .child(label(details, SOFT).text_size(px(11.)).flex_none())
        } else {
            let caption = if clip.is_some() {
                format!("片段  {details}")
            } else if part.is_some() {
                details
            } else {
                entry.display_name().to_owned()
            };
            column()
                .w(px(size + 30.))
                .h(px(size + CAPTION))
                .rounded(px(4.))
                .border_1()
                .border_color(rgb(if selected { ACTIVE } else { EDGE }))
                .bg(rgb(HEAD))
                .child(
                    row()
                        .justify_center()
                        .h(px(size))
                        .flex_none()
                        .bg(rgb(0x29252b))
                        .child(icon(symbol, accent, size * 0.52)),
                )
                .child(div().h(px(3.)).flex_none().bg(rgb(accent)))
                .child(
                    label(name, color)
                        .mx(px(5.))
                        .mt(px(2.))
                        .line_height(px(16.))
                        .truncate(),
                )
                .child(
                    label(caption, SOFT)
                        .mx(px(5.))
                        .text_size(px(10.))
                        .line_height(px(14.))
                        .truncate(),
                )
        };
        let selectable = part.is_some();
        body.id(format!("model-clip-{file}-{index}"))
            .flex_none()
            .overflow_hidden()
            .when(selected, |b| b.bg(rgb(CURRENT)))
            .when(!selected && selectable, |b| {
                b.hover(|b| b.bg(rgb(HOVER)).border_color(rgb(SOFT)))
            })
            .tooltip(move |_, cx| cx.new(|_| FieldHint(tip.clone())).into())
            .when_some(part.filter(|p| p.can_drag()), |b, part| {
                let owner = cx.weak_entity();
                b.on_drag(
                    AssetDrag(entry.path.clone(), Some(part)),
                    move |asset, _, _, cx| {
                        let owner = owner.clone();
                        cx.new(|cx| {
                            cx.on_release(move |_, cx| {
                                let _ = owner.update(cx, |s, _| s.cancel_placement());
                            })
                            .detach();
                            asset.clone()
                        })
                    },
                )
            })
            .on_mouse_down(MouseButton::Right, |_, _, cx| cx.stop_propagation())
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(move |s, _, _, cx| {
                    cx.stop_propagation();
                    if selectable {
                        s.pick_asset_row(file, Some(index));
                        cx.notify();
                    }
                }),
            )
            .into_any_element()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn children_do_not_change_source_indices_or_leak_into_following_assets() {
        let rows = ClipRows::new([(3, 0), (1, 2), (2, 1)].into_iter());
        let expected = [
            (0, None),
            (1, None),
            (1, Some(0)),
            (1, Some(1)),
            (2, None),
            (2, Some(0)),
            (3, None),
            (3, Some(0)),
            (4, None),
        ];
        assert_eq!(rows.display(5, None), expected.len());
        for (i, (slot, clip)) in expected.into_iter().enumerate() {
            assert_eq!(rows.resolve(i), (slot, clip));
            if i != 7 {
                assert_eq!(rows.display(slot, clip), i);
            }
        }
        assert_eq!(rows.step(6, 1, 5), (4, None));
        assert_eq!(rows.step(8, -1, 5), (3, None));
        assert_eq!(rows.step(1, 4, 5), (2, Some(0)));
        assert_eq!(rows.display(2, Some(7)), 4);
    }
}
