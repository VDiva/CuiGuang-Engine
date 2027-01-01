use super::model_panel::{control, section};
use super::*;
use model_inspector::{Info, Settings};

fn option(
    title: &'static str,
    id: &'static str,
    value: &'static str,
    mut draft: Settings,
    next: impl FnOnce(&mut Settings),
    enabled: bool,
    cx: &mut Context<Studio>,
) -> Div {
    next(&mut draft);
    row()
        .px_2()
        .h(px(26.))
        .gap_1()
        .flex_none()
        .child(label(title, SOFT).flex_1().truncate())
        .child(control(id, value, enabled, false, cx, move |s, _| {
            s.session.models.draft = Some(draft);
        }))
}

impl Studio {
    pub(super) fn model_audit(&self, info: &Info) -> Div {
        let d = &info.details;
        let bytes = d.vertices as u64 * 48 + d.triangles as u64 * 12;
        let mut result = column()
            .flex_none()
            .child(section("模型检查").child(div().flex_1()).child(label(
                if info.issues.is_empty() {
                    "未发现异常".to_string()
                } else {
                    format!("{} 项提示", info.issues.len())
                },
                if info.issues.is_empty() { GREEN } else { GOLD },
            )))
            .child(
                label(
                    format!("顶点与索引估算   {:.2} MiB", bytes as f64 / 1048576.),
                    SOFT,
                )
                .px_3()
                .py_1(),
            );
        for issue in &info.issues {
            result = result.child(
                div()
                    .px_3()
                    .pb_1()
                    .text_size(px(11.))
                    .text_color(rgb(GOLD))
                    .child(issue.clone()),
            );
        }
        result
    }

    pub(super) fn model_import_options(
        &self,
        info: &Info,
        obj: bool,
        cx: &mut Context<Self>,
    ) -> Div {
        let models = &self.session.models;
        let enabled = !models.saving
            && !self.session.playing
            && !self.doc.project_root.as_os_str().is_empty();
        let settings = models.draft.unwrap_or(info.settings);
        let lod = [
            "关闭  ›",
            "自动 · 万面以上  ›",
            "距离分级  ›",
            "屏幕误差  ›",
        ];
        let mut presets = row().px_2().gap_1().h(px(29.)).flex_none();
        for (id, title, value) in [
            ("preset-default", "默认", Some(Settings::default())),
            ("preset-character", "角色", Some(settings.preset(3, 2, obj))),
            ("preset-prop", "道具", Some(settings.preset(1, 1, obj))),
            ("preset-world", "场景", Some(settings.preset(5, 3, obj))),
            (
                "preset-project",
                "项目",
                info.preset.map(|v| v.compatible(obj)),
            ),
        ] {
            presets = presets.child(control(
                id,
                title,
                enabled && value.is_some(),
                false,
                cx,
                move |s, _| {
                    s.session.models.draft = value;
                },
            ));
        }
        let axes = [
            "原轴向  ›",
            "Z 向上 → Y 向上  ›",
            "−Z 向上 → Y 向上  ›",
            "绕 Y 轴 180°  ›",
        ];
        let shapes = [
            "无  ›",
            "包围盒  ›",
            "球体  ›",
            "胶囊  ›",
            "凸包  ›",
            "网格（静态）  ›",
        ];
        let mut content = column()
            .flex_none()
            .child(section("导入设置").child(div().flex_1()).child(control(
                "save-project-preset",
                if info.preset.is_some() {
                    "更新项目预设"
                } else {
                    "保存项目预设"
                },
                enabled && info.preset != Some(settings),
                false,
                cx,
                |s, cx| s.save_model_preset(cx),
            )))
            .child(presets)
            .child(
                row()
                    .px_2()
                    .h(px(26.))
                    .gap_1()
                    .flex_none()
                    .child(label("缩放", SOFT).flex_1())
                    .child(control(
                        "scale-down",
                        "÷ 10",
                        enabled && settings.scale > 0.0001,
                        false,
                        cx,
                        move |s, _| {
                            s.session.models.draft = Some(Settings {
                                scale: (settings.scale / 10.).max(0.0001),
                                ..settings
                            });
                        },
                    ))
                    .child(label(
                        format!("{:.4}", settings.scale)
                            .trim_end_matches('0')
                            .trim_end_matches('.')
                            .to_string(),
                        TEXT,
                    ))
                    .child(control(
                        "scale-up",
                        "× 10",
                        enabled && settings.scale < 10000.,
                        false,
                        cx,
                        move |s, _| {
                            s.session.models.draft = Some(Settings {
                                scale: (settings.scale * 10.).min(10000.),
                                ..settings
                            });
                        },
                    )),
            )
            .child(option(
                "坐标轴",
                "import-axis",
                axes[settings.axis],
                settings,
                |o| o.axis = (o.axis + 1) % axes.len(),
                enabled,
                cx,
            ))
            .child(option(
                "LOD",
                "import-lod",
                lod[settings.lod],
                settings,
                |o| o.lod = (o.lod + 1) % lod.len(),
                enabled,
                cx,
            ))
            .child(option(
                "自动碰撞",
                "import-shape",
                shapes[settings.collider],
                settings,
                |o| o.collider = (o.collider + 1) % shapes.len(),
                enabled,
                cx,
            ));
        if !obj {
            content = content
                .child(option(
                    "法线",
                    "import-normal",
                    if settings.normals {
                        "重新计算  ›"
                    } else {
                        "保留源数据  ›"
                    },
                    settings,
                    |o| o.normals = !o.normals,
                    enabled,
                    cx,
                ))
                .child(option(
                    "切线",
                    "import-tangent",
                    if settings.tangents {
                        "按 UV0 生成  ›"
                    } else {
                        "保留源数据  ›"
                    },
                    settings,
                    |o| o.tangents = !o.tangents,
                    enabled,
                    cx,
                ))
                .child(option(
                    "索引压缩",
                    "import-compress",
                    if settings.compact {
                        "适用时转 16 位  ›"
                    } else {
                        "关闭  ›"
                    },
                    settings,
                    |o| o.compact = !o.compact,
                    enabled,
                    cx,
                ));
        }
        let changed = settings != info.settings;
        content.child(
            row()
                .px_2()
                .h(px(30.))
                .gap_1()
                .flex_none()
                .child(
                    label("变换、碰撞和 LOD 用于新实例", MUTED)
                        .text_size(px(11.))
                        .flex_1()
                        .truncate(),
                )
                .child(control(
                    "reset-import",
                    "撤销",
                    enabled && changed,
                    false,
                    cx,
                    |s, _| {
                        s.session.models.draft = None;
                    },
                ))
                .child(control(
                    "apply-import",
                    if models.saving {
                        "处理中…"
                    } else if changed {
                        "应用"
                    } else {
                        "重导入"
                    },
                    enabled,
                    true,
                    cx,
                    |s, cx| s.import_model_options(None, cx),
                )),
        )
    }

    pub(super) fn model_extract(&self, info: &Info, cx: &mut Context<Self>) -> Div {
        let enabled = !self.session.models.saving
            && !self.session.playing
            && !self.doc.project_root.as_os_str().is_empty();
        row()
            .px_2()
            .gap_1()
            .h(px(31.))
            .flex_none()
            .child(control(
                "extract-material",
                "提取材质",
                enabled && !info.details.materials.is_empty(),
                false,
                cx,
                |s, cx| s.import_model_options(Some(false), cx),
            ))
            .child(control(
                "extract-images",
                "提取贴图",
                enabled && info.details.textures > 0,
                false,
                cx,
                |s, cx| s.import_model_options(Some(true), cx),
            ))
    }

    pub(super) fn model_preview(
        &self,
        error: Option<&str>,
        clip: Option<&str>,
        cx: &mut Context<Self>,
    ) -> Div {
        let models = &self.session.models;
        let image = models.image().filter(|_| error.is_none());
        let disabled = image.is_none();
        let light = ["正光", "侧光", "逆光"];
        // Leave space for the view controls, progress bar and playback buttons
        // when the inspector shares a short column with the hierarchy.
        let height = if clip.is_some() {
            let available = f32::from(models.animation_scroll.bounds().size.height);
            let native = ((self.session.right - 16.) * 9. / 16.).clamp(100., 180.);
            if available > 0. {
                (available - 76.).clamp(100., native)
            } else {
                native
            }
        } else {
            142.
        };
        let preview = row()
            .id("model-preview")
            .flex_none()
            .when(clip.is_some(), |b| {
                b.mx_2().rounded(px(3.)).overflow_hidden()
            })
            .min_h(px(height))
            .justify_center()
            .bg(rgb(0x383d42))
            .when_some(image, |b, image| {
                b.child(
                    img(image)
                        .w_full()
                        .h(px(height))
                        .object_fit(gpui::ObjectFit::Contain),
                )
            })
            .when(disabled, |b| {
                b.px_3().child(
                    div()
                        .text_color(rgb(SOFT))
                        .child(error.unwrap_or("正在准备预览…").to_owned()),
                )
            })
            .when(!disabled, |b| {
                b.cursor_pointer()
                    .on_mouse_down(
                        MouseButton::Left,
                        cx.listener(|s, e: &MouseDownEvent, _, cx| {
                            s.session.models.orbit = Some(e.position);
                            cx.stop_propagation();
                        }),
                    )
                    .on_scroll(cx.listener(|s, e: &ScrollEvent, _, cx| {
                        let delta = f32::from(e.delta.pixel_delta(px(16.)).y);
                        if delta != 0. {
                            let view = &mut s.session.models.view;
                            view.zoom = (view.zoom + delta.signum() as i32).clamp(-12, 12);
                            cx.notify();
                        }
                        cx.stop_propagation();
                    }))
            });
        let guidance = "拖动旋转 · 滚轮缩放";
        let caption = if let Some(name) = clip {
            let tip = format!("{name}\n{guidance}");
            row()
                .id("preview-motion")
                .flex_1()
                .min_w_0()
                .gap_1()
                .child(icon("animation", BLUE, 14.))
                .child(label(name, TEXT).truncate().flex_1())
                .tooltip(move |_, cx| cx.new(|_| FieldHint(tip.clone())).into())
                .into_any_element()
        } else {
            label(guidance, MUTED)
                .text_size(px(11.))
                .flex_1()
                .truncate()
                .into_any_element()
        };
        column().flex_none().child(preview).child(
            row()
                .px_2()
                .gap_1()
                .h(px(28.))
                .flex_none()
                .child(caption)
                .child(control(
                    "preview-light",
                    light[models.view.light],
                    !disabled,
                    false,
                    cx,
                    |s, _| {
                        let view = &mut s.session.models.view;
                        view.light = (view.light + 1) % 3;
                    },
                ))
                .child(control(
                    "preview-reset",
                    "复位",
                    !disabled,
                    false,
                    cx,
                    |s, _| {
                        s.session.models.view = Default::default();
                    },
                )),
        )
    }
}
