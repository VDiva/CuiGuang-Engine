use super::*;

impl Studio {
    pub(super) fn play_edits(&self, node: &document::Node, cx: &mut Context<Self>) -> Div {
        let tickets: Vec<_> = node
            .play_edits
            .iter()
            .map(|field| field.ticket)
            .filter(|ticket| !self.session.skipped_edits.contains(ticket))
            .collect();
        let enabled = !tickets.is_empty() && !self.session.busy;
        let id = self.doc.id;
        let mut body = column().flex_none().mx_2().mb_1().px_1().py_1().gap(px(2.))
            .rounded(px(3.)).bg(rgb(HEAD))
            .child(row().px_1().h(px(24.)).gap_1()
                .child(label("手调参数", TEXT).flex_1())
                .child(label(format!("保留选中项 ({})",tickets.len()), if enabled {TEXT} else {MUTED})
                    .id("keep-play-edits").px_2().py(px(2.)).rounded(px(2.))
                    .tooltip(|_,cx| cx.new(|_|Hint("将勾选的手调值写入编辑场景，停止后可撤销。不会复制脚本自动产生的变化。")).into())
                    .when(enabled, |b| b.cursor_pointer().bg(rgb(CURRENT)).hover(|b| b.bg(rgb(ACTIVE)))
                        .on_click(cx.listener(move |s,_,_,cx| {
                            if s.session.playing && !s.session.busy && s.doc.id == id && s.doc.group.is_empty() {
                                s.request(json!({"op":"keepPlayEdits","id":id,"tickets":tickets}));
                                cx.notify();
                            }
                        })))));
        for field in &node.play_edits {
            let ticket = field.ticket;
            let checked = !self.session.skipped_edits.contains(&ticket);
            let change = format!("{} → {}", field.before, field.after);
            let tip = format!(
                "{}\n原值  {}\n手调值  {}",
                field.name, field.before, field.after
            );
            body = body.child(
                row()
                    .id(("manual-edit", ticket))
                    .cursor_pointer()
                    .px_1()
                    .gap_1()
                    .h(px(21.))
                    .rounded(px(2.))
                    .hover(|b| b.bg(rgb(HOVER)))
                    .tooltip(move |_, cx| cx.new(|_| FieldHint(tip.clone())).into())
                    .child(checkbox(checked))
                    .child(
                        label(&field.name, SOFT)
                            .flex_1()
                            .min_w_0()
                            .truncate()
                            .text_size(px(12.)),
                    )
                    .child(
                        label(change, if checked { GOLD } else { MUTED })
                            .max_w(px(128.))
                            .truncate()
                            .text_size(px(12.)),
                    )
                    .on_click(cx.listener(move |s, _, _, cx| {
                        let skipped = &mut s.session.skipped_edits;
                        if !skipped.remove(&ticket) {
                            skipped.insert(ticket);
                        }
                        cx.notify();
                    })),
            );
        }
        body
    }
}
