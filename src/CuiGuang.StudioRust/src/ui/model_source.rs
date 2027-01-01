use super::*;
use model_panel::control;
use std::path::Path;

impl Studio {
    fn model_commands_ready(&self) -> bool {
        !(self.loading
            || self.saving
            || self.session.playing
            || self.session.busy
            || self.session.models.saving
            || self.session.assets.pending.is_some())
    }

    fn request_model_variant(&mut self, path: &Path, rebind: bool) {
        if !self.model_commands_ready() || !model_studio::native(path) {
            return;
        }
        if rebind
            && self
                .doc
                .nodes
                .get(self.doc.id)
                .and_then(|n| n.model_source.as_deref())
                != Some(path)
        {
            return;
        }
        self.request(json!({
            "op": "createAsset", "type": "modelVariant", "path": path,
            "id": self.doc.id, "rebind": rebind
        }));
    }

    pub(super) fn model_variant_row(&self, source: &Path, cx: &mut Context<Self>) -> Div {
        let path = source.to_owned();
        row()
            .flex_none()
            .px_2()
            .py_1()
            .gap_1()
            .child(label("模型工程", BLUE).flex_1().truncate())
            .child(control(
                "variant-copy",
                "创建独立变体",
                self.model_commands_ready(),
                false,
                cx,
                move |s, _| s.request_model_variant(&path, false),
            ))
    }

    pub(super) fn scene_model_link(&self, source: &Path, cx: &mut Context<Self>) -> Div {
        let enabled = self.model_commands_ready();
        let open = source.to_owned();
        let locate = source.to_owned();
        let edit = source.to_owned();
        let native = model_studio::native(source);
        let tip = source.display().to_string();
        column()
            .flex_none()
            .px_3()
            .pb_1()
            .gap_1()
            .child(
                row()
                    .gap_1()
                    .id("linked-model")
                    .child(icon("cube", BLUE, 15.))
                    .child(
                        label(
                            source.file_name().unwrap_or_default().to_string_lossy(),
                            BLUE,
                        )
                        .flex_1()
                        .truncate(),
                    )
                    .tooltip(move |_, cx| cx.new(|_| FieldHint(tip.clone())).into())
                    .child(control(
                        "locate-model",
                        "定位",
                        enabled,
                        false,
                        cx,
                        move |s, _| {
                            s.display_bottom(false);
                            s.follow_shortcut(locate.clone());
                        },
                    )),
            )
            .child(
                row()
                    .gap_1()
                    .child(control(
                        "open-source-model",
                        "编辑源模型",
                        enabled,
                        true,
                        cx,
                        move |s, cx| {
                            s.open_model_studio(Some(&open), cx);
                        },
                    ))
                    .when(native, |b| {
                        b.child(control(
                            "fork-instance",
                            "转为独立变体",
                            enabled,
                            false,
                            cx,
                            move |s, _| s.request_model_variant(&edit, true),
                        ))
                    }),
            )
            .when(native, |b| {
                b.child(
                    label("保存源工程会更新引用它的所有实例", SOFT)
                        .text_size(px(11.))
                        .truncate(),
                )
            })
    }
}
