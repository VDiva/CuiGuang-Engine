use super::*;
use model_inspector::{Details, Edit, Input, RigRole, Tab, Track};

pub(super) fn section(title: impl Into<String>) -> Div {
    row()
        .flex_none()
        .h(px(24.))
        .bg(rgb(HEAD))
        .border_y_1()
        .border_color(rgb(EDGE))
        .px_2()
        .gap_2()
        .child(
            label(title, TEXT)
                .font_weight(FontWeight::SEMIBOLD)
                .truncate(),
        )
}

fn property(name: &str, value: impl ToString) -> Div {
    row()
        .flex_none()
        .h(px(23.))
        .px_3()
        .gap_2()
        .child(label(name, SOFT).w(px(86.)))
        .child(label(value.to_string(), TEXT).flex_1().truncate())
}

fn names(title: &str, symbol: &'static str, entries: &[String], color: u32) -> Div {
    let mut list = column()
        .flex_none()
        .mt_1()
        .child(section(format!("{title}   {}", entries.len())));
    for (index, name) in entries.iter().enumerate() {
        let tip = name.clone();
        list = list.child(
            row()
                .id((symbol, index))
                .px_3()
                .h(px(22.))
                .gap_2()
                .flex_none()
                .child(icon(symbol, color, 14.))
                .child(label(name, TEXT).flex_1().truncate())
                .tooltip(move |_, cx| cx.new(|_| FieldHint(tip.clone())).into()),
        );
    }
    list
}

pub(super) fn control(
    id: &'static str,
    title: &'static str,
    enabled: bool,
    primary: bool,
    cx: &mut Context<Studio>,
    click: impl Fn(&mut Studio, &mut Context<Studio>) + 'static,
) -> AnyElement {
    row()
        .id(id)
        .flex_none()
        .h(px(22.))
        .px_2()
        .justify_center()
        .rounded(px(3.))
        .border_1()
        .border_color(rgb(EDGE))
        .bg(rgb(if primary && enabled { CURRENT } else { HEAD }))
        .child(label(title, if enabled { TEXT } else { MUTED }))
        .when(enabled, |b| {
            b.cursor_pointer()
                .hover(move |b| b.bg(rgb(if primary { ACTIVE } else { HOVER })))
                .on_click(cx.listener(move |s, _, _, cx| {
                    s.finish_clip_input();
                    click(s, cx);
                    cx.notify();
                }))
        })
        .into_any_element()
}

impl Studio {
    pub(super) fn model_panel(&self, file: &project::Entry, cx: &mut Context<Self>) -> Div {
        let models = &self.session.models;
        let info = models.info(&file.path);
        let ext = file
            .path
            .extension()
            .unwrap_or_default()
            .to_string_lossy()
            .to_uppercase();
        let mut subtitle = match info {
            Some(i) if i.size >= 1024 * 1024 => {
                format!("{ext}    ·    {:.2} MB", i.size as f64 / 1048576.)
            }
            Some(i) => format!("{ext}    ·    {:.1} KB", i.size as f64 / 1024.),
            _ => ext,
        };
        if let Some(info) = info
            && !info.issues.is_empty()
        {
            subtitle.push_str(&format!("    ·    {} 项提示", info.issues.len()));
        }
        let root = &self.session.assets.root;
        let path = file
            .path
            .strip_prefix(root.parent().unwrap_or(root))
            .unwrap_or(&file.path)
            .to_string_lossy()
            .replace('\\', "/");
        let thumb = self.session.thumbnails.lookup(root, &file.path, false, cx);
        let mut panel = column().flex_1().min_h_0().line_height(px(16.)).child(
            row()
                .p_2()
                .gap_2()
                .flex_none()
                .child(
                    row()
                        .size(px(38.))
                        .flex_none()
                        .justify_center()
                        .rounded(px(3.))
                        .bg(rgb(HEAD))
                        .child(if let Some((image, cache)) = thumb {
                            img(image)
                                .image_cache(&cache)
                                .size_full()
                                .object_fit(gpui::ObjectFit::Contain)
                                .with_fallback(|| icon("cube", BLUE, 24.).into_any_element())
                                .into_any_element()
                        } else {
                            icon("cube", BLUE, 24.).into_any_element()
                        }),
                )
                .child(
                    column()
                        .id("model-source")
                        .min_w_0()
                        .flex_1()
                        .gap(px(1.))
                        .child(
                            label(&file.title, TEXT)
                                .font_weight(FontWeight::SEMIBOLD)
                                .truncate(),
                        )
                        .child(label(subtitle, SOFT).text_size(px(11.)).truncate())
                        .tooltip({
                            let tip = path.clone();
                            move |_, cx| cx.new(|_| FieldHint(tip.clone())).into()
                        }),
                )
                .child(button("", "编辑模型", Action::OpenAsset, true, cx)),
        );
        let mut tabs = row().h(px(29.)).px_2().gap(px(1.)).pb(px(5.)).flex_none();
        for (tab, title) in [
            (Tab::Model, "模型"),
            (Tab::Rig, "骨架"),
            (Tab::Animation, "动画"),
            (Tab::Materials, "材质"),
            (Tab::Performance, "性能"),
        ] {
            let active = models.tab == tab;
            let name = if tab == Tab::Animation
                && let Some(i) = info
            {
                format!("动画 {}", i.details.clips.len())
            } else {
                title.into()
            };
            tabs = tabs.child(
                row()
                    .id(("model-tab", tab as usize))
                    .justify_center()
                    .flex_1()
                    .h(px(24.))
                    .cursor_pointer()
                    .rounded(px(2.))
                    .bg(rgb(if active { CURRENT } else { HEAD }))
                    .when(!active, |b| b.hover(|b| b.bg(rgb(HOVER))))
                    .child(label(name, if active { TEXT } else { SOFT }))
                    .on_click(cx.listener(move |s, _, _, cx| {
                        s.finish_clip_input();
                        s.session.models.set_tab(tab);
                        cx.notify();
                    })),
            );
        }
        panel = panel.child(tabs);
        let Some(info) = info else {
            let error = self.model_load_error(&file.path);
            return panel.child(
                column()
                    .p_3()
                    .gap_2()
                    .child(
                        div()
                            .text_color(rgb(if error.is_some() { RED } else { SOFT }))
                            .child(error.unwrap_or("正在读取模型…").to_owned()),
                    )
                    .when(error.is_some(), |b| {
                        b.child(row().child(button(
                            "reset",
                            "重新读取",
                            Action::Refresh,
                            false,
                            cx,
                        )))
                    })
                    .child(button("folder", "定位", Action::RevealAsset, false, cx)),
            );
        };
        let d = &info.details;
        if let Some(part) = self.selected_model_part().and_then(|row| info.part(row))
            && part.kind != "clip"
        {
            let (kind, hint) = match part.kind {
                "mesh" => ("静态网格", "拖入视口可创建独立的静态网格。"),
                "shape" => ("表情 · BlendShape", "表情跟随模型，不能单独放入场景。"),
                "material" => (
                    "材质",
                    "拖到视口替换命中的材质槽。拖到层级对象可替换全部槽。",
                ),
                _ => (
                    "骨骼",
                    "拖到同一模型实例创建挂点，将道具放到挂点下即可跟随骨骼。",
                ),
            };
            panel = panel
                .child(section(format!(
                    "{} {}   /   {}",
                    kind,
                    part.index + 1,
                    part.name
                )))
                .child(
                    div()
                        .px_2()
                        .py_1()
                        .flex_none()
                        .text_size(px(11.))
                        .text_color(rgb(SOFT))
                        .child(hint),
                );
            if part.kind == "shape" {
                let owners = d.shapes[part.index]
                    .meshes
                    .iter()
                    .filter_map(|&i| d.meshes.get(i).map(|name| format!("{} · {}", i + 1, name)))
                    .collect::<Vec<_>>();
                panel = panel.child(property("关联网格", owners.join("、")));
            }
        }
        let content = match models.tab {
            Tab::Model => column()
                .flex_none()
                .when(model_studio::native(&file.path), |b| {
                    b.child(self.model_variant_row(&file.path, cx))
                })
                .when(!d.meshes.is_empty(), |b| {
                    b.child(self.preview_panel(info, None, cx))
                })
                .when(!d.clips.is_empty(), |b| {
                    b.child(self.clip_list(d, true, cx))
                })
                .when(!d.meshes.is_empty(), |b| {
                    b.child(
                        self.model_import_options(
                            info,
                            file.path
                                .extension()
                                .is_some_and(|e| e.eq_ignore_ascii_case("obj")),
                            cx,
                        ),
                    )
                })
                .child(section("模型信息"))
                .child(property("顶点", d.vertices))
                .child(property("三角形", d.triangles))
                .child(property("节点", d.nodes))
                .child(property(
                    "网格 / 材质",
                    format!("{}  /  {}", d.meshes.len(), d.materials.len()),
                ))
                .child(property("骨骼", d.bones.len()))
                .when(!d.shapes.is_empty(), |b| {
                    let labels = d.shapes.iter().map(|s| s.name.clone()).collect::<Vec<_>>();
                    b.child(names("表情 · BlendShape", "eye", &labels, 0xd3a1ff))
                })
                .child(self.model_audit(info))
                .child(section("资源路径"))
                .child(
                    row()
                        .id("model-path")
                        .px_2()
                        .h(px(24.))
                        .flex_none()
                        .child(label(&path, SOFT).flex_1().truncate())
                        .tooltip(move |_, cx| cx.new(|_| FieldHint(path.clone())).into()),
                )
                .child(
                    row()
                        .px_2()
                        .pb_1()
                        .gap_1()
                        .flex_none()
                        .child(button("", "复制路径", Action::CopyAssetPath, false, cx))
                        .child(button("folder", "定位", Action::RevealAsset, false, cx)),
                )
                .child(names("网格", "wire", &d.meshes, BLUE)),
            Tab::Rig => column()
                .flex_none()
                .child(self.rig_tools(file, d, false, cx))
                .child(section("骨架信息"))
                .child(property(
                    "动画类型",
                    if d.skins > 0 && d.clips.is_empty() {
                        "已绑定，无内嵌动作"
                    } else if d.skins > 0 {
                        "骨骼动画"
                    } else if !d.clips.is_empty() {
                        "节点动画"
                    } else if d.nodes > 1 {
                        "静态节点层级"
                    } else {
                        "静态模型"
                    },
                ))
                .child(property("节点", d.nodes))
                .child(property("蒙皮", d.skins))
                .child(property("骨骼", d.bones.len()))
                .when(!d.bones.is_empty(), |b| {
                    b.child(names("骨骼列表", "animation", &d.bones, GOLD))
                })
                .when(d.bones.is_empty() && d.rig_role(&file.path).is_ok(), |b| {
                    b.child(label("无蒙皮骨骼，可按节点名称匹配。", MUTED).p_3())
                }),
            Tab::Performance => self.model_performance(info, &file.path, cx),
            Tab::Materials => column()
                .flex_none()
                .child(section("材质信息"))
                .child(property("材质", d.materials.len()))
                .child(property("纹理", d.textures))
                .child(self.model_extract(info, cx))
                .when(!d.materials.is_empty(), |b| {
                    b.child(names("材质列表", "sphere", &d.materials, GREEN))
                })
                .when(d.materials.is_empty(), |b| {
                    b.child(label("此模型没有内嵌材质。", MUTED).p_3())
                }),
            Tab::Animation => column()
                .flex_none()
                .when(!d.meshes.is_empty(), |b| {
                    let edit = models.edit.as_ref().filter(|e| e.duration > 0.);
                    b.child(self.preview_panel(info, edit, cx))
                })
                .child(self.clip_list(d, false, cx))
                .when(d.clips.is_empty(), |b| {
                    b.child(label("此模型没有内嵌动画片段。", MUTED).p_3())
                })
                .child(self.rig_tools(file, d, true, cx))
                .when_some(models.edit.as_ref(), |b, e| {
                    b.child(self.clip_editor(d, e, cx))
                }),
        };
        panel.child(
            div()
                .id(("model-details", models.tab as usize))
                .flex_1()
                .min_h_0()
                .overflow_y_scroll()
                .when(models.tab == Tab::Animation, |b| {
                    b.track_scroll(&models.animation_scroll)
                })
                .child(content.pb_3()),
        )
    }

    fn rig_tools(
        &self,
        file: &project::Entry,
        details: &Details,
        compact: bool,
        cx: &mut Context<Self>,
    ) -> Div {
        let role = details.rig_role(&file.path);
        if compact && role.is_err() {
            return div();
        }
        let source_only = role == Ok(RigRole::SourceOnly);
        let title = match (source_only, compact) {
            (true, _) => "配置 Rig",
            (false, true) => "复用动作",
            (false, false) => "配置 Rig / 复用动作",
        };
        let blocked = match role {
            Err(reason) => Some(reason),
            _ if self.doc.project_root.as_os_str().is_empty() => {
                Some("请在项目的 Assets 中打开模型。")
            }
            _ if self.session.playing => Some("请先停止运行，再配置骨架。"),
            _ if self.session.models.saving => Some("正在保存动画片段…"),
            _ => None,
        };
        let path = file.path.clone();
        let button = control(
            "open-model-rig",
            title,
            blocked.is_none(),
            !compact,
            cx,
            move |s, cx| s.open_model_rig(&path, cx),
        );
        let mut tools = column().flex_none().p_2().gap_1();
        if compact {
            tools = tools.child(
                row()
                    .gap_2()
                    .child(
                        label(format!("Rig   {}", details.rig_label()), SOFT)
                            .flex_1()
                            .truncate(),
                    )
                    .child(button),
            );
        } else {
            tools = tools.child(button);
        }
        if !details.motion_source.is_empty() {
            tools = tools.child(
                div()
                    .text_size(px(11.))
                    .text_color(rgb(GREEN))
                    .child(details.motion_source.clone()),
            );
        }
        if !compact || source_only || details.clips.is_empty() || blocked.is_some() {
            let tip = blocked.unwrap_or(if source_only && details.clips.is_empty() {
                "此文件没有网格或动画，仅可配置骨架。"
            } else if source_only {
                "此模型没有网格。保存 Rig 配置后，可在目标模型中选它作为动作来源。"
            } else if !details.motion_source.is_empty() {
                "打开 Rig 可检查动作来源、校正姿势和管理引用。此处的片段列表只显示模型内嵌动作。"
            } else {
                "在 Rig 中选择来源并预览。点「引用当前」或「引用全部」，再拖入场景即可播放。"
            });
            tools = tools.child(div().text_size(px(11.)).text_color(rgb(SOFT)).child(tip));
        }
        if compact {
            tools
        } else {
            column()
                .flex_none()
                .child(section("Rig 配置").child(div().flex_1()).child(label(
                    details.rig_label(),
                    if details.rig.is_empty() { SOFT } else { GREEN },
                )))
                .child(tools)
        }
    }

    fn clip_list(&self, d: &Details, summary: bool, cx: &mut Context<Self>) -> Div {
        let models = &self.session.models;
        let mut rows = column()
            .id("source-clips")
            .flex_none()
            .overflow_y_scroll()
            .max_h(px(if summary { 72. } else { 96. }))
            .bg(rgb(0x1e1e1e))
            .when(!summary, |b| b.track_scroll(&models.list));
        for (i, clip) in d.clips.iter().enumerate() {
            let selected = !summary && models.edit.as_ref().is_some_and(|e| e.clip == i);
            let title = clip.name.clone();
            rows = rows.child(
                row()
                    .id(("source-clip", i))
                    .flex_none()
                    .gap_2()
                    .px_2()
                    .h(px(24.))
                    .when(selected, |b| b.bg(rgb(CURRENT)))
                    .when(!selected, |b| b.hover(|b| b.bg(rgb(HOVER))))
                    .cursor_pointer()
                    .child(icon("play", if selected { TEXT } else { 0xe885b2 }, 13.))
                    .child(label(&title, TEXT).truncate().flex_1())
                    .child(
                        label(
                            format!("{:.3} s", clip.duration),
                            if selected { TEXT } else { SOFT },
                        )
                        .text_size(px(11.)),
                    )
                    .tooltip(move |_, cx| cx.new(|_| FieldHint(title.clone())).into())
                    .on_click(cx.listener(move |s, _, _, cx| {
                        s.finish_clip_input();
                        s.select_model_clip(i);
                        cx.notify();
                    })),
            );
        }
        column()
            .flex_none()
            .child(
                section(format!("动画片段   {}", d.clips.len()))
                    .child(div().flex_1())
                    .child(
                        label(
                            if summary {
                                "单击预览与裁剪".to_owned()
                            } else if let Some(edit) = &models.edit {
                                format!("编辑帧率   {} fps", edit.fps)
                            } else {
                                String::new()
                            },
                            SOFT,
                        )
                        .text_size(px(11.)),
                    ),
            )
            .child(rows)
    }

    fn clip_field(&self, field: Input, value: &str, cx: &mut Context<Self>) -> Div {
        let active = self.editing(Field::Clip(field));
        let original = value.to_owned();
        row()
            .flex_1()
            .min_w_0()
            .h(px(22.))
            .overflow_hidden()
            .rounded(px(2.))
            .border_1()
            .border_color(rgb(if active { ACTIVE } else { EDGE }))
            .bg(rgb(BLACK))
            .cursor_text()
            .child(if active {
                self.editor_field(cx)
            } else {
                label(value, TEXT).px_1().flex_1().truncate()
            })
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(move |s, _, _, cx| {
                    cx.stop_propagation();
                    s.finish_clip_input();
                    s.session.models.pause();
                    s.begin_text(Field::Clip(field), original.clone());
                    cx.notify();
                }),
            )
            .on_mouse_down_out(cx.listener(move |s, _, _, cx| {
                if s.editing(Field::Clip(field)) {
                    s.finish_clip_input();
                    cx.notify();
                }
            }))
    }

    fn preview_panel(
        &self,
        info: &model_inspector::Info,
        edit: Option<&Edit>,
        cx: &mut Context<Self>,
    ) -> Div {
        let models = &self.session.models;
        if info.large() && !models.load_large {
            return row()
                .px_2()
                .h(px(33.))
                .gap_1()
                .child(
                    label(format!("{} 个三角面", info.details.triangles), SOFT)
                        .flex_1()
                        .truncate(),
                )
                .child(control(
                    "load-large-model",
                    "加载预览",
                    true,
                    false,
                    cx,
                    |s, _| s.session.models.load_large = true,
                ));
        }
        let Some(e) = edit else {
            return self.model_preview(models.still_error.as_deref(), None, cx);
        };
        let clip = &info.details.clips[e.clip];
        let range = e.range();
        let playable = range.is_some() && e.preview_error.is_none();
        let play_label = if e.playback.is_some() {
            "暂停"
        } else if range.is_some_and(|bounds| bounds != (0, e.last)) {
            "播放选段"
        } else {
            "播放"
        };
        let current = e.frame();
        self.model_preview(e.preview_error.as_deref(), Some(&clip.name), cx)
            .child(progress(e, cx))
            .child(
                row()
                    .px_2()
                    .gap_1()
                    .h(px(30.))
                    .flex_none()
                    .child(control(
                        "preview-clip",
                        play_label,
                        playable,
                        true,
                        cx,
                        |s, _| {
                            if let Some(e) = &mut s.session.models.edit {
                                e.toggle();
                            }
                        },
                    ))
                    .child(control(
                        "replay-clip",
                        "重播",
                        playable,
                        false,
                        cx,
                        |s, _| {
                            if let Some(e) = &mut s.session.models.edit {
                                e.play(true);
                            }
                        },
                    ))
                    .child(
                        label(format!("{current} / {} 帧", e.last), SOFT)
                            .text_size(px(11.))
                            .ml_1()
                            .truncate()
                            .flex_1(),
                    )
                    .child(
                        label(
                            format!("{:.2} / {:.2} s", e.seconds(current), e.duration),
                            TEXT,
                        )
                        .text_size(px(11.))
                        .flex_none(),
                    ),
            )
    }

    fn clip_editor(&self, d: &Details, e: &Edit, cx: &mut Context<Self>) -> Div {
        let models = &self.session.models;
        let clip = &d.clips[e.clip];
        let mut editor = column().flex_none().child(
            section(format!("裁剪   {}", clip.name))
                .child(div().flex_1())
                .child(label(format!("{} 轨道", clip.channels), SOFT).flex_none()),
        );
        if e.duration <= 0. {
            return editor.child(label("此片段没有可裁剪的时长。", GOLD).p_3());
        }
        let range = e.range();
        let valid = range.is_some();
        let busy = models.saving;
        let can_save = !busy && valid && !e.name.trim().is_empty() && !self.session.playing;
        let (a, b) = range.unwrap_or((0, e.last));
        let length = e.seconds(b) - e.seconds(a);
        editor = editor
            .child(timeline(e, a, b, cx))
            .child(
                row()
                    .px_2()
                    .gap_2()
                    .h(px(29.))
                    .flex_none()
                    .child(label("起始帧", SOFT))
                    .child(self.clip_field(Input::Start, &e.start, cx))
                    .child(label("结束帧", SOFT))
                    .child(self.clip_field(Input::End, &e.end, cx)),
            )
            .child(
                row()
                    .px_2()
                    .gap_2()
                    .h(px(29.))
                    .flex_none()
                    .child(label("片段名", SOFT))
                    .child(self.clip_field(Input::Name, &e.name, cx)),
            )
            .child(
                row()
                    .px_2()
                    .gap_1()
                    .h(px(29.))
                    .flex_none()
                    .child(label("另存为", SOFT).mr_1())
                    .child(control(
                        "clip-motion",
                        "角色动画",
                        true,
                        !e.glb,
                        cx,
                        |s, _| {
                            if let Some(e) = &mut s.session.models.edit {
                                e.glb = false;
                                e.saved = None;
                            }
                        },
                    ))
                    .child(control("clip-model", "GLB", true, e.glb, cx, |s, _| {
                        if let Some(e) = &mut s.session.models.edit {
                            e.glb = true;
                            e.saved = None;
                        }
                    }))
                    .child(label(if e.glb { ".glb" } else { ".cganim" }, MUTED).text_size(px(11.))),
            )
            .child(
                row()
                    .px_2()
                    .gap_1()
                    .h(px(31.))
                    .flex_none()
                    .child(
                        label(
                            if valid {
                                format!("选段   {length:.3} s")
                            } else {
                                "范围无效".into()
                            },
                            if valid { BLUE } else { RED },
                        )
                        .flex_1()
                        .truncate(),
                    )
                    .child(control("reset-clip", "还原", !busy, false, cx, |s, _| {
                        let m = &mut s.session.models;
                        if let Some(e) = &m.edit {
                            m.reset_edit(e.clip);
                        }
                    }))
                    .child(control(
                        "export-clip",
                        if busy { "保存中…" } else { "保存片段" },
                        can_save,
                        true,
                        cx,
                        |s, cx| s.export_clip(cx),
                    )),
            );
        let message = match &e.saved {
            _ if !valid => format!("请输入 0 至 {} 的整数，结束帧须大于起始帧。", e.last),
            _ if e.name.trim().is_empty() => "请填写片段名称。".into(),
            _ if self.session.playing => "请先停止运行再保存片段。".into(),
            Some(Err(reason)) => reason.clone(),
            Some(Ok(path)) => {
                let saved = path.clone();
                return editor.child(
                    row()
                        .px_2()
                        .gap_1()
                        .child(
                            label(
                                format!(
                                    "已保存  {}",
                                    path.file_name().unwrap_or_default().to_string_lossy()
                                ),
                                GREEN,
                            )
                            .flex_1()
                            .truncate(),
                        )
                        .child(control(
                            "locate-clip",
                            "定位",
                            true,
                            false,
                            cx,
                            move |_, cx| cx.reveal_path(&saved),
                        )),
                );
            }
            _ => "拖动蓝色端点裁剪，单击轨道查看姿势。片段保存在模型旁。".into(),
        };
        let error = !valid || e.name.trim().is_empty() || matches!(e.saved, Some(Err(_)));
        editor.child(
            div()
                .px_2()
                .pt_1()
                .text_size(px(11.))
                .text_color(rgb(if error { RED } else { MUTED }))
                .child(message),
        )
    }
}

fn progress(e: &Edit, cx: &mut Context<Studio>) -> Div {
    let position = gpui::relative(e.frame() as f32 / e.last as f32);
    let track = div()
        .relative()
        .flex_1()
        .h(px(5.))
        .rounded(px(3.))
        .bg(rgb(BLACK))
        .child(div().h_full().w(position).rounded(px(3.)).bg(rgb(ACTIVE)))
        .child(
            div()
                .absolute()
                .left(position)
                .ml(px(-5.))
                .top(px(-2.5))
                .size(px(10.))
                .rounded_full()
                .bg(rgb(BLUE)),
        );
    draggable_track(track, Track::Progress, cx)
}

fn timeline(e: &Edit, a: u32, b: u32, cx: &mut Context<Studio>) -> Div {
    let fraction = |frame| gpui::relative(frame as f32 / e.last as f32);
    let mut track = div().relative().flex_1().h(px(14.)).bg(rgb(BLACK)).child(
        div()
            .absolute()
            .left(fraction(a))
            .w(fraction(b - a))
            .h_full()
            .bg(rgb(CURRENT)),
    );
    for i in 1..10 {
        track = track.child(
            div()
                .absolute()
                .left(gpui::relative(i as f32 / 10.))
                .w(px(1.))
                .h(px(4.))
                .bg(rgb(MUTED)),
        );
    }
    for frame in [a, b] {
        track = track.child(
            div()
                .absolute()
                .left(fraction(frame))
                .ml(px(-3.))
                .top(px(-2.))
                .rounded(px(2.))
                .w(px(6.))
                .h(px(18.))
                .bg(rgb(BLUE)),
        );
    }
    track = track.child(
        div()
            .absolute()
            .left(fraction(e.frame()))
            .ml(px(-1.))
            .top(px(-3.))
            .w(px(2.))
            .h(px(20.))
            .bg(rgb(GOLD)),
    );
    draggable_track(track, Track::Trim, cx)
}

fn draggable_track(track: Div, kind: Track, cx: &mut Context<Studio>) -> Div {
    let geometry = std::rc::Rc::new(std::cell::Cell::new(None));
    let measure = geometry.clone();
    let track = track.child(
        canvas(
            |_, _, _| (),
            move |bounds, _, _, _| measure.set(Some(bounds)),
        )
        .absolute()
        .inset_0(),
    );
    row()
        .mx_2()
        .px_1()
        .h(px(if kind == Track::Trim { 24. } else { 18. }))
        .flex_none()
        .cursor(CursorStyle::ResizeLeftRight)
        .child(track)
        .on_mouse_down(
            MouseButton::Left,
            cx.listener(move |s, event: &MouseDownEvent, _, cx| {
                cx.stop_propagation();
                s.finish_clip_input();
                if let Some(bounds) = geometry.get() {
                    s.session.models.start_drag(bounds, event.position.x, kind);
                }
                cx.notify();
            }),
        )
}
