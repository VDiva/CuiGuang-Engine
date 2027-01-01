use super::*;

pub(super) fn info(id: &'static str, text: String, color: u32) -> impl IntoElement {
    label(text.clone(), color)
        .id(id)
        .truncate()
        .text_size(px(12.))
        .tooltip(move |_, cx| cx.new(|_| FieldHint(text.clone())).into())
}

impl Studio {
    pub(crate) fn inspect_performance(&mut self) {
        if self.session.playing || !self.inspector_ready() {
            return;
        }
        self.wide = false;
        self.close_diagnostics();
        self.session.drawer_closed = false;
        if !self.session.profiling || self.session.review.is_some() {
            self.session.close_review();
            self.session.profiling = true;
            self.viewport.post(json!({"op":"profile","value":true}));
        }
        self.request(json!({"op":"scenePerformance"}));
    }

    pub(super) fn performance_toolbar(&self, cx: &mut Context<Self>) -> Div {
        let perf = &self.session.perf;
        let live = self.session.review.is_none();
        let armed = perf.armed.is_some();
        let budget = format!("预算 {:.2} ms", perf.limit());
        let compare = perf.compare.is_some();
        let ready = self.session.profile.is_some();
        let can_scan = self.inspector_ready() && !self.session.playing;
        let bar = row()
            .gap_3()
            .px_2()
            .h_full()
            .flex_none()
            .child(
                label(budget, TEXT)
                    .id("profile-budget")
                    .cursor_pointer()
                    .tooltip(|_, cx| {
                        cx.new(|_| Hint("轮换慢帧阈值 · 25 ms、60、90、120、30 FPS"))
                            .into()
                    })
                    .on_click(cx.listener(|s, _, _, cx| {
                        s.session.perf.next_limit();
                        cx.notify();
                    })),
            )
            .when(live, |b| {
                b.child(
                    label(
                        if armed {
                            "等待慢帧 · 取消"
                        } else {
                            "自动抓慢帧"
                        },
                        if armed { GOLD } else { BLUE },
                    )
                    .id("profile-arm")
                    .cursor_pointer()
                    .tooltip(|_, cx| {
                        cx.new(|_| Hint("捕获下一次超出预算的样本及其后续至少四帧"))
                            .into()
                    })
                    .on_click(cx.listener(move |s, _, _, cx| {
                        s.session.perf.armed = if armed {
                            None
                        } else {
                            if let Some(p) = s.session.profile.as_mut() {
                                p.selected = None;
                            }
                            Some(s.session.perf.last_seen.unwrap_or(-1))
                        };
                        cx.notify();
                    })),
                )
            })
            .child(
                label(
                    if compare {
                        "取消对比"
                    } else {
                        "对比快照"
                    },
                    BLUE,
                )
                .id("profile-vs")
                .cursor_pointer()
                .on_click(cx.listener(move |s, _, _, cx| {
                    if compare {
                        s.session.perf.compare = None;
                    } else {
                        s.pick_profile(true, cx);
                    }
                    cx.notify();
                })),
            )
            .child(
                label("详细 CSV", if ready { BLUE } else { MUTED })
                    .id("profile-csv-all")
                    .when(ready, |b| {
                        b.cursor_pointer().on_click(cx.listener(|s, _, _, cx| {
                            if let Some(p) = s.session.profile.as_ref() {
                                match p.write_frames(true) {
                                    Ok(path) => cx.reveal_path(&path),
                                    Err(e) => s.error(e.to_string()),
                                }
                            }
                        }))
                    }),
            )
            .child(
                label("渲染 CSV", if ready { BLUE } else { MUTED })
                    .id("render-csv")
                    .when(ready, |b| {
                        b.cursor_pointer().on_click(cx.listener(|s, _, _, cx| {
                            if let Some(p) = s.session.profile.as_ref() {
                                match p.write_render_frames() {
                                    Ok(path) => cx.reveal_path(&path),
                                    Err(e) => s.error(e.to_string()),
                                }
                            }
                        }))
                    }),
            )
            .children(
                [("textures", "图集引用"), ("navigation", "导航路径")]
                    .into_iter()
                    .map(|(section, text)| {
                        label(text, if live { BLUE } else { MUTED })
                            .id(section)
                            .when(live, |b| {
                                b.cursor_pointer().on_click(cx.listener(move |s, _, _, cx| {
                                    s.request_diagnostics(section, 0, None);
                                    cx.notify();
                                }))
                            })
                    }),
            )
            .child(
                label("场景体检", if can_scan { GREEN } else { MUTED })
                    .id("profile-audit")
                    .tooltip(|_, cx| {
                        cx.new(|_| Hint("停止运行后检查当前编辑场景，查看资源开销并定位对象"))
                            .into()
                    })
                    .when(can_scan, |b| {
                        b.cursor_pointer().on_click(cx.listener(|s, _, _, cx| {
                            s.inspect_performance();
                            cx.notify();
                        }))
                    }),
            );
        div().flex_none().h(px(27.)).bg(rgb(HEAD)).child(
            div()
                .id("profile-actions")
                .h_full()
                .overflow_x_scroll()
                .child(bar),
        )
    }

    pub(crate) fn close_diagnostics(&mut self) {
        if self.session.perf.diagnostics.take().is_some() {
            self.viewport.post(json!({"op":"endDiagnostics"}));
        }
    }

    pub(crate) fn request_diagnostics(
        &mut self,
        section: &str,
        page: usize,
        address: Option<&str>,
    ) {
        if self.inspector_ready() && self.session.profiling && self.session.review.is_none() {
            self.request(
                json!({"op":"runtimeDiagnostics","section":section,"page":page,"address":address}),
            );
        }
    }

    pub(super) fn diagnostics_panel(&self, cx: &mut Context<Self>) -> Div {
        let report = self.session.perf.diagnostics.as_ref().unwrap();
        let page = report.page;
        let nav = report.section == "navigation";
        let title = match report.section.as_str() {
            "navigation" => "导航路径",
            "references" => "引用对象",
            _ => "图集引用",
        };
        let mut bar = row()
            .h(px(27.))
            .px_2()
            .gap_3()
            .flex_none()
            .bg(rgb(HEAD))
            .child(label(
                format!("{title}    {} / {}", page + 1, report.pages),
                TEXT,
            ))
            .child(
                label("返回帧分析", BLUE)
                    .id("diagnostics-back")
                    .cursor_pointer()
                    .on_click(cx.listener(|s, _, _, cx| {
                        s.close_diagnostics();
                        cx.notify();
                    })),
            );
        for (id, text, next) in [
            ("diag-prev", "上一页", page.checked_sub(1)),
            (
                "diag-next",
                "下一页",
                (page + 1 < report.pages).then_some(page + 1),
            ),
            ("diag-refresh", "刷新", Some(page)),
        ] {
            if let Some(next) = next {
                let section = report.section.clone();
                let address = report.address.clone();
                bar = bar.child(
                    label(text, BLUE)
                        .id(id)
                        .cursor_pointer()
                        .on_click(cx.listener(move |s, _, _, cx| {
                            s.request_diagnostics(&section, next, address.as_deref());
                            cx.notify();
                        })),
                );
            }
        }
        if report.section == "references" {
            bar = bar.child(
                label("返回图集", BLUE)
                    .id("diag-textures")
                    .cursor_pointer()
                    .on_click(cx.listener(|s, _, _, cx| {
                        s.request_diagnostics("textures", 0, None);
                        cx.notify();
                    })),
            );
        }
        let mut body = column().gap_1().p_2().child(info(
            "diagnostics-summary",
            report.summary.clone(),
            GREEN,
        ));
        for (i, item) in report.rows.iter().enumerate() {
            let text = item.title.clone();
            let mut line = row().h(px(25.)).flex_none().gap_2().child(
                label(text.clone(), if item.pinned { GOLD } else { TEXT })
                    .id(("diag-row", i))
                    .flex_1()
                    .min_w_0()
                    .truncate()
                    .tooltip(move |_, cx| cx.new(|_| FieldHint(text.clone())).into()),
            );
            if let Some(address) = item.address.clone() {
                line = line.child(
                    label("引用对象", BLUE)
                        .id(("diag-refs", i))
                        .cursor_pointer()
                        .on_click(cx.listener(move |s, _, _, cx| {
                            s.request_diagnostics("references", 0, Some(&address));
                            cx.notify();
                        })),
                );
            }
            if let (Some(id), Some(key)) = (item.id, item.key) {
                if nav {
                    let pin = if item.pinned { -1 } else { id as i64 };
                    line=line.child(label(if item.pinned {"隐藏路径"} else {"显示路径"},GREEN)
                        .id(("diag-show",i)).cursor_pointer()
                        .on_click(cx.listener(move|s,_,_,cx|{
                            if s.inspector_ready() && s.session.profiling && s.session.review.is_none(){
                                s.request(json!({"op":"runtimeDiagnostics","section":"navigation","page":page,"pin":pin,"key":key}));
                                cx.notify();
                            }
                        })));
                }
                if !self.session.playing
                    && self.doc.nodes.get(id).is_some_and(|n| n.view_key == key)
                {
                    line = line.child(
                        label("定位", BLUE)
                            .id(("diag-locate", i))
                            .cursor_pointer()
                            .on_click(cx.listener(move |s, _, _, cx| {
                                if s.inspector_ready()
                                    && !s.session.playing
                                    && s.doc.nodes.get(id).is_some_and(|n| n.view_key == key)
                                {
                                    s.select(id);
                                    if s.doc.id == id && !s.session.game {
                                        s.viewport.post(json!({"op":"focus"}));
                                    }
                                    cx.notify();
                                }
                            })),
                    );
                }
            }
            body = body.child(line);
        }
        column()
            .flex_1()
            .min_h_0()
            .child(
                div()
                    .id("diag-toolbar")
                    .flex_none()
                    .overflow_x_scroll()
                    .child(bar),
            )
            .child(
                div()
                    .id((title, page))
                    .flex_1()
                    .min_h_0()
                    .overflow_y_scroll()
                    .child(body),
            )
    }

    pub(super) fn inspection_panel(&self, cx: &mut Context<Self>) -> Div {
        let report = self.session.perf.inspection.as_ref().unwrap();
        let revision = report.revision;
        let mut body=column().gap_1().p_2()
            .child(info("inspection-summary",report.summary.clone(),TEXT))
            .child(info("inspection-note","按类别列出开销靠前的 10 项。源网格与贴图为编辑场景估算，实际绘制和上传量见帧分析。".into(),SOFT));
        for (i, item) in report.findings.iter().enumerate() {
            let (id, key) = (item.id, item.key);
            let title = format!("{}    {}    {}", item.group, item.name, item.detail);
            let active =
                self.inspector_ready() && self.doc.nodes.get(id).is_some_and(|n| n.view_key == key);
            body=body.child(row().h(px(25.)).flex_none().gap_2()
                .child(label(title.clone(),if id==self.doc.id {GOLD} else {TEXT})
                    .id(("audit-title",i)).flex_1().min_w_0().truncate()
                    .tooltip(move |_,cx|cx.new(|_|FieldHint(title.clone())).into()))
                .when(item.lod && active,|b|b.child(label("添加 LOD",GREEN).id(("audit-lod",i))
                    .cursor_pointer().tooltip(|_,cx|cx.new(|_|Hint("添加距离 LOD（20 / 55 m），可能影响远景细节，Ctrl+Z 可撤销")).into())
                    .on_click(cx.listener(move |s,_,_,cx|{
                        if s.inspector_ready() && !s.session.playing {
                            s.request(json!({"op":"inspectedLod","id":id,"key":key,"revision":revision}));
                            cx.notify();
                        }
                    }))))
                .when(active,|b|b.child(label("定位",BLUE).id(("audit-locate",i)).cursor_pointer()
                    .on_click(cx.listener(move |s,_,_,cx|{
                        if s.inspector_ready() && s.doc.nodes.get(id).is_some_and(|n|n.view_key==key) {
                            s.select(id);
                            if s.doc.id==id && !s.session.game {s.viewport.post(json!({"op":"focus"}));}
                            cx.notify();
                        }
                    })))));
        }
        column()
            .flex_1()
            .min_h_0()
            .child(
                row()
                    .h(px(27.))
                    .px_2()
                    .gap_3()
                    .flex_none()
                    .bg(rgb(HEAD))
                    .child(label("场景性能体检", TEXT))
                    .child(
                        label("重新检查", BLUE)
                            .id("audit-refresh")
                            .cursor_pointer()
                            .on_click(cx.listener(|s, _, _, cx| {
                                s.inspect_performance();
                                cx.notify();
                            })),
                    )
                    .child(
                        label("返回帧分析", BLUE)
                            .id("audit-return")
                            .cursor_pointer()
                            .on_click(cx.listener(|s, _, _, cx| {
                                s.session.perf.inspection = None;
                                cx.notify();
                            })),
                    ),
            )
            .child(
                div()
                    .id("audit-list")
                    .flex_1()
                    .min_h_0()
                    .overflow_y_scroll()
                    .child(body),
            )
    }
}
