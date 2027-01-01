use super::*;

const PANORAMA_HINT: &str = "选择一张经纬全景图，建议宽高比 2∶1。支持 HDR、PNG、JPG、BMP 和 TIFF。";
const FACES_HINT: &str = "同时选择六张同尺寸方图，以 px、nx、py、ny、pz、nz 命名或作为后缀，如 sky_px.png。正前方为 −Z，上方为 +Y。";

// Cancellation or an incomplete selection must never clear the current sky.
fn import_request(
    id: usize,
    index: usize,
    paths: &[PathBuf],
    faces: bool,
) -> Result<Value, &'static str> {
    match paths {
        [path] if !faces && !path.as_os_str().is_empty() => {
            Ok(json!({"op":"panorama", "id":id, "index":index, "path":path}))
        }
        [_, _, _, _, _, _] if faces => {
            Ok(json!({"op":"panorama", "id":id, "index":index, "paths":paths}))
        }
        _ if faces => Err("请选择六张同尺寸方图，文件名分别以 px、nx、py、ny、pz、nz 结尾。"),
        _ => Err("请拖入一张全景图或六张天空盒方图。"),
    }
}

impl Studio {
    fn sky_ready(&self, id: usize, index: usize) -> bool {
        self.inspector_ready()
            && !self.session.playing
            && self.doc.group.is_empty()
            && self.doc.id == id
            && self
                .doc
                .nodes
                .get(id)
                .and_then(|node| node.components.get(index))
                .is_some_and(|name| name == "EnvironmentComponent")
    }

    pub(crate) fn import_sky(&mut self, id: usize, index: usize, paths: &[PathBuf], faces: bool) {
        if !self.sky_ready(id, index) {
            return;
        }
        match import_request(id, index, paths, faces) {
            Ok(data) => {
                self.cancel_inspector_input();
                self.status = if faces {
                    "正在合成六面天空盒…"
                } else {
                    "正在导入全景图…"
                }
                .into();
                self.request(data);
            }
            Err(message) => self.error(message),
        }
    }

    fn choose_sky(&mut self, id: usize, index: usize, faces: bool, cx: &mut Context<Self>) {
        if !self.sky_ready(id, index) {
            return;
        }
        let revision = self.reqs.next;
        let task = cx.prompt_for_paths(gpui::PathPromptOptions {
            files: true,
            directories: false,
            multiple: faces,
            prompt: Some(
                if faces {
                    "导入六面贴图"
                } else {
                    "导入全景图"
                }
                .into(),
            ),
        });
        cx.spawn(async move |this, cx| {
            let result = task.await;
            let _ = this.update(cx, |s, cx| {
                match result {
                    Ok(Ok(None)) | Err(_) => return,
                    Ok(Err(error)) => s.error(format!("无法选择天空贴图  {error}")),
                    Ok(Ok(Some(paths))) => {
                        // The native picker is asynchronous. A reloaded document may reuse the same indices.
                        if s.reqs.next != revision || !s.sky_ready(id, index) {
                            s.error("场景或选择已变更，请重新选择天空贴图。");
                        } else {
                            s.import_sky(id, index, &paths, faces);
                        }
                    }
                }
                cx.notify();
            });
        })
        .detach();
    }

    pub(super) fn sky_inspector(
        &self,
        index: usize,
        prop: &document::Property,
        enabled: bool,
        cx: &mut Context<Self>,
    ) -> impl IntoElement + use<> {
        let id = self.doc.id;
        let name = prop.value.as_str().unwrap_or_default();
        let mapped = !name.is_empty();
        let tip = prop.tooltip.clone().unwrap_or_else(|| PANORAMA_HINT.into());
        let mut body = column()
            .id(("sky-drop", index))
            .flex_none()
            .mx_2()
            .my_1()
            .p_2()
            .gap_1()
            .bg(rgb(0x1b1b1b))
            .rounded(px(4.));
        if !self.doc.group.is_empty() {
            return body.child(label("单独选中主平行光即可编辑天空盒", SOFT));
        }
        let mut title = row()
            .h(px(22.))
            .gap_2()
            .child(icon(if mapped { "image" } else { "light" }, GOLD, 16.))
            .child(
                label("天空盒", TEXT)
                    .font_weight(FontWeight::SEMIBOLD)
                    .flex_none(),
            )
            .child(
                label(if mapped { name } else { "程序天空" }, SOFT)
                    .id(("sky-source", index))
                    .min_w_0()
                    .flex_1()
                    .truncate()
                    .tooltip(move |_, cx| cx.new(|_| FieldHint(tip.clone())).into()),
            );
        if mapped && !self.session.playing {
            title = title.child(
                row()
                    .id(("sky-reset", index))
                    .flex_none()
                    .gap_1()
                    .h_full()
                    .px_1()
                    .rounded(px(3.))
                    .cursor_pointer()
                    .hover(|b| b.bg(rgb(HOVER)))
                    .tooltip(|_, cx| {
                        cx.new(|_| Hint("移除全景贴图，恢复程序天空，保留亮度等设置"))
                            .into()
                    })
                    .child(icon("reset", SOFT, 13.))
                    .child(label("恢复默认", SOFT))
                    .on_click(cx.listener(move |s, _, _, cx| {
                        if s.sky_ready(id, index) {
                            s.cancel_inspector_input();
                            s.request(json!({"op":"panorama","id":id,"index":index,"path":""}));
                            cx.notify();
                        }
                    })),
            );
        }
        body = body.child(title);
        if !prop.primary_light {
            return body.child(
                row()
                    .gap_1()
                    .child(label("仅主平行光的环境生效", GOLD).flex_1().truncate())
                    .when(!self.session.playing, |b| {
                        b.child(button("focus", "前往设置", Action::SkySettings, false, cx))
                    }),
            );
        }
        if !self.session.playing {
            let mut buttons = row().gap_1();
            for (faces, symbol, caption, tip) in [
                (false, "image", "导入全景图…", PANORAMA_HINT),
                (true, "cube", "六面贴图…", FACES_HINT),
            ] {
                buttons = buttons.child(
                    row()
                        .id(("sky-import", 2 * index + faces as usize))
                        .flex_1()
                        .h(px(25.))
                        .justify_center()
                        .gap_1()
                        .rounded(px(3.))
                        .bg(rgb(if faces { HEAD } else { CURRENT }))
                        .hover(|b| b.bg(rgb(if faces { HOVER } else { ACTIVE })))
                        .cursor_pointer()
                        .tooltip(move |_, cx| cx.new(|_| FieldHint(tip.into())).into())
                        .child(icon(symbol, TEXT, 14.))
                        .child(label(caption, TEXT))
                        .on_click(
                            cx.listener(move |s, _, _, cx| s.choose_sky(id, index, faces, cx)),
                        ),
                );
            }
            body = body
                .child(buttons)
                .child(label("拖入一张 2∶1 全景图或六张方图", SOFT).text_size(px(11.)));
        }
        for (visible, hint) in [
            (!enabled, "勾选「场景环境」后设置生效"),
            (prop.solid_background, "主摄像机的「纯色背景」遮住了天空"),
            (prop.drive_sun, "运行时，昼夜循环会控制天空亮度和旋转"),
        ] {
            if visible {
                body = body.child(label(hint, GOLD).text_size(px(11.)));
            }
        }
        body.when(!self.session.playing, |b| {
            b.drag_over::<AssetDrag>(|b, _, _, _| b.bg(rgb(CURRENT)))
                .on_drop(cx.listener(move |s, asset: &AssetDrag, _, cx| {
                    cx.stop_propagation();
                    if asset.1.is_none() {
                        s.import_sky(id, index, std::slice::from_ref(&asset.0), false);
                    }
                    cx.notify();
                }))
                .drag_over::<gpui::ExternalPaths>(|b, _, _, _| b.bg(rgb(CURRENT)))
                .on_drop(cx.listener(move |s, files: &gpui::ExternalPaths, _, cx| {
                    cx.stop_propagation();
                    let paths = files.paths();
                    s.import_sky(id, index, paths, paths.len() > 1);
                    cx.notify();
                }))
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn sky_import_distinguishes_panorama_cube_and_cancellation() {
        let files = ["nz", "px", "pz", "nx", "ny", "py"]
            .map(|face| PathBuf::from(format!("天空_{face}.png")));
        let one = import_request(4, 2, &files[..1], false).unwrap();
        assert_eq!(
            one,
            json!({"op":"panorama","index":2,"id":4,"path":"天空_nz.png"})
        );
        let six = import_request(4, 2, &files, true).unwrap();
        assert_eq!(six, json!({"op":"panorama","index":2,"id":4,"paths":files}));
        assert!(import_request(4, 2, &[], false).is_err());
        assert!(import_request(4, 2, &[PathBuf::new()], false).is_err());
        assert!(import_request(4, 2, &files[..1], true).is_err());
        assert!(import_request(4, 2, &files[..5], true).is_err());
    }
}
