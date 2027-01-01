use super::*;
use crate::debug_tools::Filter;

impl Studio {
    pub(super) fn profile_toolbar(&self, width: f32, cx: &mut Context<Self>) -> Div {
        let ready = self
            .session
            .profile
            .as_ref()
            .is_some_and(|p| !p.timeline.is_empty());
        let mut tools = row()
            .flex_none()
            .h(px(27.))
            .px_2()
            .gap(px(5.))
            .bg(rgb(HEAD))
            .child(
                label("打开快照", BLUE)
                    .id("capture-open")
                    .cursor_pointer()
                    .px_1()
                    .tooltip(|_, cx| {
                        cx.new(|_| Hint("打开 .cgprofile 文件，保留当前分析记录"))
                            .into()
                    })
                    .on_click(cx.listener(|s, _, _, cx| s.open_profile(cx))),
            )
            .child(
                label("保存快照", if ready { BLUE } else { MUTED })
                    .id("capture-save")
                    .px_1()
                    .when(ready, |b| {
                        b.cursor_pointer()
                            .tooltip(|_, cx| {
                                cx.new(|_| Hint("保存本轮所有已采集帧和当前选帧，可在此重新打开"))
                                    .into()
                            })
                            .on_click(cx.listener(|s, _, _, cx| s.save_profile(cx)))
                    }),
            )
            .child(divider());
        if !ready {
            return tools;
        }
        for (forward, title) in [(false, "上一帧"), (true, "下一帧")] {
            tools = tools.child(
                label(title, TEXT)
                    .id(title)
                    .px_1()
                    .cursor_pointer()
                    .rounded(px(2.))
                    .hover(|b| b.bg(rgb(HOVER)))
                    .on_click(cx.listener(move |s, _, _, cx| {
                        if let Some(p) = s.session.profile.as_mut() {
                            s.session.perf.armed = None;
                            p.adjacent(forward);
                        }
                        cx.notify();
                    })),
            );
        }
        tools = tools.child(self.frame_navigation(width, cx));
        if let Some(review) = self.session.review.as_ref() {
            let detail = format!("回看 {}    {}", review.scene, review.file.display());
            tools.child(
                label(format!("回看 · {}", review.scene), GOLD)
                    .id("capture-name")
                    .flex_1()
                    .min_w_0()
                    .truncate()
                    .tooltip(move |_, cx| cx.new(|_| FieldHint(detail.clone())).into()),
            )
        } else if width > 720. {
            tools.child(label("单击柱形可锁定或释放选帧", MUTED).flex_1().truncate())
        } else {
            tools
        }
    }

    pub(super) fn frame_navigation(&self, width: f32, cx: &mut Context<Self>) -> Div {
        let mut controls = row().gap(px(4.)).flex_none();
        let Some(p) = self.session.profile.as_ref() else {
            return controls;
        };
        for (nav, caption, tip) in [
            (0u32, "峰值", "定位这一轮采样中帧间隔最长的一帧"),
            (1, "上一慢帧", "上一帧超过所选预算的样本"),
            (2, "下一慢帧", "下一帧超过所选预算的样本"),
        ] {
            if nav == 1 && width < 515. || nav == 2 && width < 455. {
                continue;
            }
            let enabled = nav == 0 || p.samples.iter().any(|&ms| ms > self.session.perf.limit());
            controls = controls.child(
                label(caption, if enabled { TEXT } else { MUTED })
                    .id(("frame-selection", nav))
                    .px_1()
                    .rounded(px(2.))
                    .tooltip(move |_, cx| cx.new(|_| Hint(tip)).into())
                    .when(enabled, |b| {
                        b.cursor_pointer()
                            .hover(|b| b.bg(rgb(HOVER)))
                            .on_click(cx.listener(move |s, _, _, cx| {
                                if let Some(p) = s.session.profile.as_mut() {
                                    s.session.perf.armed = None;
                                    p.selected = if nav == 0 {
                                        p.peak()
                                    } else {
                                        p.over_budget(nav == 2,s.session.perf.limit())
                                    };
                                    cx.notify();
                                }
                            }))
                    }),
            );
        }
        controls
    }

    pub(super) fn console_filters(&self, width: f32, count: usize, cx: &mut Context<Self>) -> Div {
        let view = &self.session.log_view;
        let logs = &self.session.logs;
        let active = self.editing(Field::LogSearch);
        let mut controls = row()
            .flex_none()
            .h(px(31.))
            .px_2()
            .gap(px(4.))
            .bg(rgb(HEAD));
        for (mode, title, total) in [
            (Filter::All, "全部", logs.len()),
            (
                Filter::Errors,
                "错误",
                logs.iter().filter(|l| l.failed).count(),
            ),
            (
                Filter::Diagnostics,
                "编译诊断",
                logs.iter().filter(|l| l.diagnostic).count(),
            ),
        ] {
            let selected = view.filter == mode;
            let text = if mode == Filter::Diagnostics && view.total_errors > total {
                format!("{title} {total}/{}", view.total_errors)
            } else {
                format!("{title} {total}")
            };
            controls = controls.child(
                label(
                    text,
                    if !selected && mode == Filter::Errors && total != 0 {
                        RED
                    } else {
                        TEXT
                    },
                )
                .id(title)
                .flex_none()
                .cursor_pointer()
                .px(px(6.))
                .py(px(2.))
                .rounded(px(3.))
                .when(mode == Filter::Diagnostics, |b| {
                    b.tooltip(|_, cx| {
                        cx.new(|_| Hint("最近一次编译的错误，最多显示前 50 条。分母为错误总数。"))
                            .into()
                    })
                })
                .when(selected, |b| b.bg(rgb(CURRENT)))
                .hover(|b| b.bg(rgb(HOVER)))
                .on_click(cx.listener(move |s, _, _, cx| {
                    s.session.log_view.filter = mode;
                    cx.notify();
                })),
            );
        }
        controls
            .child(
                label(
                    if view.collapse {
                        "已折叠重复"
                    } else {
                        "折叠重复"
                    },
                    TEXT,
                )
                .id("log-collapse")
                .flex_none()
                .cursor_pointer()
                .px_2()
                .py(px(2.))
                .rounded(px(3.))
                .when(view.collapse, |b| b.bg(rgb(CURRENT)))
                .hover(|b| b.bg(rgb(HOVER)))
                .on_click(cx.listener(|s, _, _, cx| {
                    s.session.log_view.collapse = !s.session.log_view.collapse;
                    cx.notify();
                })),
            )
            .child(
                row()
                    .flex_1()
                    .min_w_0()
                    .h(px(23.))
                    .px_1()
                    .gap_1()
                    .rounded(px(3.))
                    .cursor_text()
                    .border_1()
                    .border_color(rgb(if active { ACTIVE } else { EDGE }))
                    .bg(rgb(BLACK))
                    .child(icon("search", MUTED, 14.))
                    .child(if active {
                        self.editor_field(cx)
                    } else if view.query.is_empty() {
                        label("搜索消息、脚本名或错误代码", MUTED)
                            .flex_1()
                            .truncate()
                    } else {
                        label(&view.query, TEXT).flex_1().truncate()
                    })
                    .when(!view.query.is_empty(), |b| {
                        b.child(
                            row()
                                .id("log-clear-search")
                                .cursor_pointer()
                                .child(icon("close", SOFT, 15.))
                                .on_mouse_down(
                                    MouseButton::Left,
                                    cx.listener(|s, _, _, cx| {
                                        cx.stop_propagation();
                                        s.session.log_view.query.clear();
                                        s.session.text = None;
                                        cx.notify();
                                    }),
                                ),
                        )
                    })
                    .on_mouse_down(
                        MouseButton::Left,
                        cx.listener(|s, _, _, cx| {
                            s.begin_text(Field::LogSearch, s.session.log_view.query.clone());
                            cx.notify();
                        }),
                    )
                    .on_mouse_down_out(cx.listener(|s, _, _, cx| {
                        if s.editing(Field::LogSearch) {
                            s.session.text = None;
                            cx.notify();
                        }
                    })),
            )
            .when(width > 620., |b| {
                b.child(label(format!("{count} 行"), SOFT).flex_none().px_1())
            })
    }
}
