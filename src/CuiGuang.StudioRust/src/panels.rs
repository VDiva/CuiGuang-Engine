use super::*;
impl Studio {
    fn select_asset(&mut self, index: Option<usize>) {
        self.session.text = None;
        self.session.selected_asset = index;
        if self.selected_media().is_some() {
            self.entry = None;
            self.session.anchor_picker = false;
        }
    }

    pub(super) fn asset_menu(&self) -> Menu {
        if self.doc.project_root.as_os_str().is_empty() {
            Menu::Projects
        } else {
            Menu::Assets
        }
    }

    fn asset_context(
        &mut self,
        folder: Option<PathBuf>,
        index: Option<usize>,
        w: &mut Window,
        cx: &mut Context<Self>,
    ) {
        cx.stop_propagation();
        self.select_asset(index);
        if let Some(path) = folder {
            self.session.assets.embedded = false;
            self.session.assets.go(path);
            self.session.selected_asset = None;
        }
        let menu = if self.selected_file().is_some() {
            Menu::AssetContext
        } else {
            self.asset_menu()
        };
        self.act(Action::Menu(menu), w, cx);
        cx.notify();
    }

    fn asset_input(&self, kind: project::NewAsset, cx: &mut Context<Self>) -> Div {
        row()
            .flex_1()
            .min_w_0()
            .gap_2()
            .ml_2()
            .child(label(kind.title(), TEXT).flex_none())
            .when(kind == project::NewAsset::Config, |b| {
                let browser = &self.session.assets;
                let title = browser
                    .configs
                    .get(browser.config)
                    .map(|c| c.title.clone())
                    .unwrap_or_default();
                b.child(
                    row()
                        .id("config-type")
                        .max_w(px(185.))
                        .cursor_pointer()
                        .gap_1()
                        .px_2()
                        .h(px(23.))
                        .bg(rgb(HOVER))
                        .child(label(title, BLUE).truncate())
                        .child(icon("down", TEXT, 14.))
                        .on_click(cx.listener(move |s, _, window, cx| {
                            let labels = s
                                .session
                                .assets
                                .configs
                                .iter()
                                .map(|c| {
                                    format!("{}    ·    {}", c.title, c.class).replace('&', "&&")
                                })
                                .collect::<Vec<_>>();
                            if let Some(choice) =
                                commands::choose(labels.iter().map(String::as_str), window)
                            {
                                s.session.assets.config = choice;
                                s.begin_asset(kind);
                                cx.notify();
                            }
                        })),
                )
            })
            .child(
                row()
                    .h(px(23.))
                    .flex_1()
                    .min_w_0()
                    .bg(rgb(BLACK))
                    .rounded(px(3.))
                    .border_1()
                    .border_color(rgb(ACTIVE))
                    .child(self.editor_field(cx))
                    .when(!kind.extension().is_empty(), |b| {
                        b.child(label(kind.extension(), MUTED).pr_1())
                    }),
            )
            .child(
                row()
                    .id("confirm-new-asset")
                    .px_2()
                    .h(px(23.))
                    .gap_1()
                    .rounded(px(3.))
                    .bg(rgb(CURRENT))
                    .hover(|b| b.bg(rgb(0x3971ac)))
                    .cursor_pointer()
                    .child(icon("check", TEXT, 14.))
                    .child(label("创建", TEXT))
                    .on_click(cx.listener(|s, _, w, cx| s.finish_asset_input(true, w, cx))),
            )
            .child(
                row()
                    .id("cancel-new-asset")
                    .px_2()
                    .h(px(23.))
                    .rounded(px(3.))
                    .hover(|b| b.bg(rgb(HOVER)))
                    .cursor_pointer()
                    .child(label("取消", SOFT))
                    .on_click(cx.listener(|s, _, w, cx| s.finish_asset_input(false, w, cx))),
            )
    }

    fn loading_view(&self, cx: &mut Context<Self>) -> Div {
        use gpui::{Animation, AnimationExt};
        let failed = !self.loading && self.failed;
        let title = if failed {
            "场景未能显示".to_owned()
        } else {
            format!("正在打开  {}", self.opening)
        };
        let detail = if failed {
            self.status.as_str()
        } else if self.loading {
            "正在准备场景资源…"
        } else {
            "正在绘制第一帧…"
        };
        column()
            .absolute()
            .inset_0()
            .items_center()
            .justify_center()
            .overflow_hidden()
            .bg(rgb(0x20242b))
            .gap(px(12.))
            .px(px(24.))
            .child(icon("logo", if failed { RED } else { ACTIVE }, 44.))
            .child(
                label(title, TEXT)
                    .text_size(px(17.))
                    .font_weight(FontWeight::MEDIUM)
                    .max_w_full()
                    .truncate(),
            )
            .child(
                label(detail, if failed { RED } else { SOFT })
                    .max_w_full()
                    .truncate(),
            )
            .when(failed, |d| {
                d.child(button("history", "项目中心", Action::Hub, false, cx))
            })
            .when(!failed, |d| {
                d.child(
                    div()
                        .relative()
                        .mt(px(6.))
                        .w(px(188.))
                        .h(px(3.))
                        .rounded_full()
                        .bg(rgb(0x394351))
                        .child(
                            div()
                                .absolute()
                                .w(px(48.))
                                .h_full()
                                .rounded_full()
                                .bg(rgb(ACTIVE))
                                .with_animation(
                                    "scene-loading",
                                    Animation::new(Duration::from_millis(1500)).repeat(),
                                    |bar, t| {
                                        bar.left(px(70. * (1. - (std::f32::consts::TAU * t).cos())))
                                    },
                                ),
                        ),
                )
            })
    }

    fn scene(&self, cx: &mut Context<Self>) -> Div {
        let surface = self.viewport.clone();
        let ready = self.has_frame && !self.loading;
        let game = self.session.game;
        let mut bar = row()
            .h(px(34.))
            .flex_none()
            .bg(rgb(HEAD))
            .child(tab("cube", "场景", Action::View(false), !game, cx))
            .child(tab("game", "游戏", Action::View(true), game, cx))
            .child(div().flex_1());
        if !game {
            bar = bar
                .child(button("grid", "", Action::Grid, self.grid, cx))
                .child(button("wire", "", Action::Wire, self.wire, cx))
                .when(self.session.before_2d.is_none(), |bar| {
                    bar.child(button(
                        "camera",
                        if self.session.ortho {
                            "正交"
                        } else {
                            "透视"
                        },
                        Action::Projection,
                        self.session.ortho,
                        cx,
                    ))
                })
                .child(button(
                    "",
                    "2D",
                    Action::PlaneView,
                    self.session.before_2d.is_some(),
                    cx,
                ))
                .child(divider())
                .child(button("focus", "", Action::Focus, false, cx))
                .child(button("home", "", Action::Home, false, cx));
        }
        bar = bar
            .child(button("eye", "实时", Action::Live, self.live, cx))
            .child(divider())
            .child(button("expand", "", Action::Expand, self.wide, cx));
        column().flex_1().min_w_0().bg(rgb(BLACK)).child(bar).child(
            div()
                .relative()
                .flex_1()
                .min_h_0()
                .child(
                    canvas(
                        |_, _, _| (),
                        move |bounds, _, window, _| {
                            surface.arrange(bounds, window.scale_factor(), ready)
                        },
                    )
                    .size_full(),
                )
                .when(!ready, |d| d.child(self.loading_view(cx)))
                .on_mouse_down(MouseButton::Left, cx.listener(Self::pointer_down))
                .on_mouse_down(MouseButton::Right, cx.listener(Self::pointer_down))
                .on_mouse_down(MouseButton::Middle, cx.listener(Self::pointer_down))
                .on_scroll(cx.listener(|s, e: &ScrollEvent, _, _| {
                    if s.has_frame && !s.loading && !s.session.game {
                        s.session.context_click = None;
                        let delta = f32::from(e.delta.pixel_delta(px(16.)).y) * 0.015;
                        s.viewport.post(json!({"op":"zoom","delta":delta}));
                    }
                })),
        )
    }

    fn browser(&self, width: f32, cx: &mut Context<Self>) -> Div {
        let a = &self.session.assets;
        let mut folders = column().py_1();
        let embedded = a.embedded;
        for (i, path) in std::iter::once(None)
            .chain(std::iter::once(Some(&a.root)))
            .chain(a.folders.iter().map(Some))
            .enumerate()
        {
            let file = path.cloned();
            let selected = path.map_or(embedded, |p| !embedded && p == &a.folder);
            let title = match i {
                0 => "场景网格".into(),
                _ => path
                    .unwrap()
                    .file_name()
                    .unwrap_or_default()
                    .to_string_lossy()
                    .into_owned(),
            };
            folders = folders.child(
                row()
                    .id(("dir", i))
                    .h(px(24.))
                    .gap(px(7.))
                    .pl(px(if i > 1 { 34. } else { 14. }))
                    .pr_1()
                    .cursor_pointer()
                    .when(selected, |b| b.bg(rgb(CURRENT)))
                    .hover(|b| b.bg(rgb(HOVER)))
                    .child(icon(
                        if i == 0 { "wire" } else { "folder" },
                        if i == 0 { BLUE } else { GOLD },
                        15.,
                    ))
                    .child(label(title, if selected { TEXT } else { SOFT }).truncate())
                    .when_some(file.clone(), |row, path| {
                        row.on_mouse_down(
                            MouseButton::Right,
                            cx.listener(move |s, _, w, cx| {
                                s.asset_context(Some(path.clone()), None, w, cx);
                            }),
                        )
                    })
                    .on_click(cx.listener(move |s, _, _, cx| {
                        let assets = &mut s.session.assets;
                        assets.embedded = file.is_none();
                        assets.filter.clear();
                        if let Some(p) = &file {
                            assets.go(p.clone());
                        }
                        s.session.text = None;
                        s.session.selected_asset = None;
                        cx.notify();
                    })),
            );
        }
        let rail = self.session.left;
        let columns = ((width - rail - 26.) / 94.).max(1.) as usize;
        let term = a.filter.to_lowercase();
        let hits: Vec<usize> = if embedded {
            self.doc
                .nodes
                .iter()
                .enumerate()
                .filter(|(_, n)| {
                    n.meshes > 0 && (term.is_empty() || n.name.to_lowercase().contains(&term))
                })
                .map(|p| p.0)
                .collect()
        } else {
            a.files
                .iter()
                .enumerate()
                .filter(|(_, n)| term.is_empty() || n.title.to_lowercase().contains(&term))
                .map(|p| p.0)
                .collect()
        };
        let count = hits.len();
        if let Some(index) = a.reveal.take()
            && let Some(position) = hits.iter().position(|i| *i == index)
        {
            a.scroll
                .scroll_to_item(position / columns, ScrollStrategy::Nearest);
        }
        let mut grid = column().flex_1().min_w_0().child(
            row()
                .flex_none()
                .h(px(26.))
                .px_2()
                .border_b_1()
                .border_color(rgb(EDGE))
                .when(!embedded && a.folder != a.root, |b| {
                    b.child(
                        row()
                            .id("up-folder")
                            .cursor_pointer()
                            .px_1()
                            .hover(|b| b.bg(rgb(HOVER)))
                            .child(label("上一级   /", BLUE))
                            .on_click(cx.listener(|s, _, _, cx| {
                                let a = &mut s.session.assets;
                                if let Some(path) = a.folder.parent() {
                                    a.go(path.to_path_buf());
                                }
                                s.session.selected_asset = None;
                                s.session.text = None;
                                cx.notify();
                            })),
                    )
                })
                .child(label(a.location(), SOFT).truncate())
                .child(div().flex_1())
                .child(label(format!("{count} 项"), MUTED)),
        );
        if count == 0 {
            grid = grid.child(
                row()
                    .flex_1()
                    .justify_center()
                    .child(label("没有匹配的资源", MUTED)),
            );
        } else {
            grid = grid.child(
                div()
                    .flex_1()
                    .min_h_0()
                    .px_2()
                    .py_1()
                    .overflow_hidden()
                    .child(
                        gpui::uniform_list(
                            "assets",
                            count.div_ceil(columns),
                            cx.processor(move |s, range: std::ops::Range<usize>, _, cx| {
                                range
                                    .map(|line| {
                                        let mut cards = row().h(px(84.)).gap(px(4.));
                                        for &i in
                                            &hits[line * columns..((line + 1) * columns).min(count)]
                                        {
                                            let (symbol, title, selected) = if embedded {
                                                let n = &s.doc.nodes[i];
                                                (node_icon(n), n.name.clone(), s.doc.id == i)
                                            } else {
                                                let entry = &s.session.assets.files[i];
                                                (
                                                    entry.icon,
                                                    entry.title.clone(),
                                                    s.session.selected_asset == Some(i),
                                                )
                                            };
                                            let glyph = if symbol == "image" {
                                                gpui::img(s.session.assets.files[i].path.clone())
                                                    .size(px(46.))
                                                    .object_fit(gpui::ObjectFit::Contain)
                                                    .into_any_element()
                                            } else {
                                                icon(
                                                    symbol,
                                                    match symbol {
                                                        "script" => GREEN,
                                                        "folder" => GOLD,
                                                        "audio" => 0xd0a6ff,
                                                        "file" => SOFT,
                                                        _ => BLUE,
                                                    },
                                                    37.,
                                                )
                                                .into_any_element()
                                            };
                                            let drag = (!embedded && !s.session.playing)
                                                .then(|| &s.session.assets.files[i].path)
                                                .filter(|path| {
                                                    asset_menu::apply_label(path).is_some()
                                                })
                                                .map(|path| AssetDrag(path.clone()));
                                            cards = cards.child(
                                                column()
                                                    .id(("card", i))
                                                    .justify_center()
                                                    .items_center()
                                                    .gap(px(3.))
                                                    .cursor_pointer()
                                                    .rounded(px(4.))
                                                    .w(px(90.))
                                                    .h(px(79.))
                                                    .px_1()
                                                    .flex_none()
                                                    .when(selected, |b| b.bg(rgb(CURRENT)))
                                                    .hover(|b| b.bg(rgb(HOVER)))
                                                    .child(row().h(px(46.)).child(glyph))
                                                    .when_some(drag, |card, asset| {
                                                        card.on_drag(asset, |asset, _, _, cx| {
                                                            cx.new(|_| asset.clone())
                                                        })
                                                    })
                                                    .when(!embedded, |card| {
                                                        card.on_mouse_down(
                                                            MouseButton::Right,
                                                            cx.listener(move |s, _, w, cx| {
                                                                let folder = s
                                                                    .session
                                                                    .assets
                                                                    .files
                                                                    .get(i)
                                                                    .filter(|entry| {
                                                                        entry.icon == "folder"
                                                                    })
                                                                    .map(|entry| {
                                                                        entry.path.clone()
                                                                    });
                                                                s.asset_context(
                                                                    folder,
                                                                    Some(i),
                                                                    w,
                                                                    cx,
                                                                );
                                                            }),
                                                        )
                                                    })
                                                    .child(
                                                        label(title, TEXT)
                                                            .max_w(px(80.))
                                                            .text_size(px(11.))
                                                            .truncate(),
                                                    )
                                                    .on_mouse_down(
                                                        MouseButton::Left,
                                                        cx.listener(
                                                            move |s, e: &MouseDownEvent, w, cx| {
                                                                if embedded {
                                                                    s.select(i);
                                                                    s.reveal();
                                                                    if e.click_count == 2 {
                                                                        s.act(Action::Focus, w, cx);
                                                                    }
                                                                } else if let Some(entry) = s
                                                                    .session
                                                                    .assets
                                                                    .files
                                                                    .get(i)
                                                                    .cloned()
                                                                {
                                                                    s.select_asset(Some(i));
                                                                    s.status = entry
                                                                        .path
                                                                        .display()
                                                                        .to_string();
                                                                    if e.click_count == 2 {
                                                                        s.open_selected(w, cx);
                                                                    }
                                                                }
                                                                cx.notify();
                                                            },
                                                        ),
                                                    ),
                                            );
                                        }
                                        cards
                                    })
                                    .collect::<Vec<_>>()
                            }),
                        )
                        .size_full()
                        .track_scroll(&a.scroll),
                    ),
            );
        }
        div()
            .flex()
            .flex_1()
            .min_h_0()
            .on_mouse_down(
                MouseButton::Right,
                cx.listener(|s, _, w, cx| {
                    s.asset_context(None, None, w, cx);
                }),
            )
            .child(
                div()
                    .id("folders")
                    .w(px(rail))
                    .flex_none()
                    .overflow_y_scroll()
                    .border_r_1()
                    .border_color(rgb(EDGE))
                    .child(folders),
            )
            .child(grid)
    }

    fn bottom(&self, width: f32, cx: &mut Context<Self>) -> Div {
        let console = self.session.console;
        let profiling = self.session.profiling;
        let logs = &self.session.logs;
        let mut bar = row()
            .h(px(31.))
            .pr_2()
            .bg(rgb(HEAD))
            .flex_none()
            .child(tab(
                "folder",
                "项目",
                Action::Bottom(false),
                !console && !profiling,
                cx,
            ))
            .child(tab(
                "console",
                "控制台",
                Action::Bottom(true),
                console && !profiling,
                cx,
            ))
            .when(!logs.is_empty(), |b| {
                b.child(label(
                    logs.len().to_string(),
                    if logs.iter().any(|l| l.failed) {
                        RED
                    } else {
                        MUTED
                    },
                ))
            })
            .child(tab("profile", "帧分析", Action::Profiler, profiling, cx));
        let panel = column()
            .h(px(self.session.bottom))
            .flex_none()
            .bg(rgb(PANEL));
        if profiling {
            bar = bar
                .child(div().flex_1())
                .child(label("实时采样    ·    F8 停止", GREEN))
                .child(button("close", "", Action::Profiler, false, cx));
            let panel = panel.child(bar);
            let Some(p) = &self.session.profile else {
                return panel.child(label("正在采集帧间隔…", SOFT).p_3());
            };
            let max = p.samples.iter().copied().fold(0.0, f64::max);
            let slow = p.samples.iter().filter(|&&n| n > 25.).count();
            let scale = (self.session.bottom - 109.).max(25.) as f64 / max.max(25.);
            let summary = format!(
                "{:.1} FPS     均值 {:.2} ms     P95 {:.2} ms     峰值 {:.2} ms     超过 25 ms   {}/{}",
                1000. / p.mean.max(0.001),
                p.mean,
                p.p95,
                max,
                slow,
                p.samples.len()
            );
            let details = format!(
                "模拟  {:.2} ms      渲染与呈现等待  {:.2} ms      ·      CPU 计时      ·      最近 {} 帧",
                p.simulation,
                p.render,
                p.samples.len()
            );
            return panel.child(
                column()
                    .flex_1()
                    .overflow_hidden()
                    .gap_2()
                    .p_3()
                    .child(label(summary, TEXT).truncate())
                    .child(
                        row()
                            .bg(rgb(BLACK))
                            .items_end()
                            .flex_1()
                            .gap(px(1.))
                            .overflow_hidden()
                            .children(p.samples.iter().map(|&t| {
                                div().flex_1().h(px((t * scale).max(1.) as f32)).bg(rgb(
                                    if t > 25. {
                                        RED
                                    } else if t > 16.67 {
                                        GOLD
                                    } else {
                                        ACTIVE
                                    },
                                ))
                            })),
                    )
                    .child(label(details, SOFT).truncate().text_size(px(12.))),
            );
        }
        if console {
            if let Some(source) = &self.session.source {
                let name = source
                    .path
                    .file_name()
                    .unwrap_or_default()
                    .to_string_lossy();
                bar = bar
                    .child(divider())
                    .child(
                        label(format!("{}:{}", name, source.line), BLUE)
                            .truncate()
                            .flex_1(),
                    )
                    .child(button("script", "打开源码", Action::OpenSource, false, cx))
                    .child(button("open", "定位", Action::RevealSource, false, cx))
                    .child(button("close", "", Action::Bottom(true), false, cx));
                return panel.child(bar).child(
                    div().flex_1().min_h_0().overflow_hidden().child(
                        gpui::uniform_list(
                            "source",
                            source.lines.len(),
                            cx.processor(|s, range: std::ops::Range<usize>, _, _| {
                                let source = s.session.source.as_ref().unwrap();
                                range
                                    .map(|i| {
                                        row()
                                            .h(px(22.))
                                            .w_full()
                                            .font_family("Consolas")
                                            .px_2()
                                            .when(i + 1 == source.line, |b| b.bg(rgb(CURRENT)))
                                            .child(
                                                label(
                                                    format!("{:>5}", i + 1),
                                                    if i + 1 == source.line { GOLD } else { MUTED },
                                                )
                                                .w(px(58.)),
                                            )
                                            .child(
                                                label(&source.lines[i], TEXT).flex_1().truncate(),
                                            )
                                    })
                                    .collect::<Vec<_>>()
                            }),
                        )
                        .size_full()
                        .track_scroll(&source.scroll),
                    ),
                );
            }
            bar = bar
                .child(div().flex_1())
                .when(logs.iter().any(|l| l.location.is_some()), |b| {
                    b.child(label("双击诊断定位源码", MUTED).mr_2())
                })
                .child(button("script", "检查脚本 F6", Action::Diagnose, false, cx))
                .child(button("trash", "清空", Action::Clear, false, cx));
            let mut messages = column();
            for entry in logs.iter().rev() {
                let line = &entry.text;
                let location = entry.location.clone();
                let color = if entry.failed { RED } else { SOFT };
                let message = line.clone();
                messages = messages.child(
                    row()
                        .px_3()
                        .py_1()
                        .gap_2()
                        .border_b_1()
                        .border_color(rgb(HEAD))
                        .cursor_pointer()
                        .child(icon(
                            if location.is_some() {
                                "script"
                            } else {
                                "console"
                            },
                            color,
                            15.,
                        ))
                        .child(div().flex_1().text_color(rgb(color)).child(line.clone()))
                        .on_mouse_down(
                            MouseButton::Left,
                            cx.listener(move |s, e: &MouseDownEvent, _, cx| {
                                if e.click_count == 2 {
                                    if let Some((path, line)) = &location {
                                        s.show_source(path.clone(), *line);
                                        s.open_script(path, *line);
                                        cx.notify();
                                        return;
                                    }
                                    cx.write_to_clipboard(gpui::ClipboardItem::new_string(
                                        message.clone(),
                                    ));
                                }
                            }),
                        ),
                );
            }
            panel.child(bar).child(
                div()
                    .id("logs")
                    .flex_1()
                    .min_h_0()
                    .overflow_y_scroll()
                    .child(messages),
            )
        } else {
            bar = bar.child(divider());
            if let Some(Field::NewAsset(kind)) = self.session.text.as_ref().map(|text| text.field) {
                bar = bar.child(self.asset_input(kind, cx));
            } else {
                let menu = self.asset_menu();
                bar = bar
                    .child(button(
                        "plus",
                        if matches!(menu, Menu::Projects) {
                            "项目"
                        } else {
                            "新建"
                        },
                        Action::Menu(menu),
                        false,
                        cx,
                    ))
                    .child(div().flex_1())
                    .when_some(
                        self.selected_file()
                            .and_then(|entry| asset_menu::apply_label(&entry.path)),
                        |b, label| b.child(button("plus", label, Action::ApplyAsset, false, cx)),
                    )
                    .when(
                        self.session.selected_asset.is_some() && !self.session.assets.embedded,
                        |b| b.child(button("open", "定位", Action::RevealAsset, false, cx)),
                    )
                    .child(row().w(px(196.)).child(self.search(true, cx)))
                    .child(button("reset", "", Action::Refresh, false, cx));
            }
            panel.child(bar).child(self.browser(width, cx))
        }
    }

    fn resize(&self, index: u8, cx: &mut Context<Self>) -> AnyElement {
        div()
            .id(("resize", index as usize))
            .flex_none()
            .bg(rgb(EDGE))
            .hover(|b| b.bg(rgb(ACTIVE)))
            .when(index == 2, |b| {
                b.h(px(4.)).cursor(CursorStyle::ResizeUpDown)
            })
            .when(index != 2, |b| {
                b.w(px(4.)).cursor(CursorStyle::ResizeLeftRight)
            })
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(move |s, e: &MouseDownEvent, _, _| {
                    let a = &mut s.session;
                    let pos = if index == 2 {
                        e.position.y
                    } else {
                        e.position.x
                    };
                    a.resize = Some((
                        index,
                        pos.into(),
                        [a.left, a.right, a.bottom][index as usize],
                    ));
                }),
            )
            .into_any_element()
    }
}

impl Render for Studio {
    fn render(&mut self, w: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
        let width = f32::from(w.viewport_size().width) - self.session.right - 4.;
        let media = self
            .selected_media()
            .filter(|_| !self.loading && !self.wide);
        if media.is_none() {
            self.viewport.hide_preview();
        }
        column()
            .size_full()
            .bg(rgb(BLACK))
            .text_color(rgb(TEXT))
            .text_size(px(12.))
            .font_family("Microsoft YaHei UI")
            .track_focus(&self.focus)
            .on_drop(cx.listener(|s, files: &gpui::ExternalPaths, w, cx| {
                if let [path] = files.paths() {
                    s.open_asset(path, w);
                } else {
                    s.error("请一次拖入一个场景、项目或模型。");
                }
                cx.notify();
            }))
            .on_key_down(cx.listener(Self::key))
            .on_key_up(cx.listener(Self::key_up))
            .on_modifiers_changed(cx.listener(|s, e: &gpui::ModifiersChangedEvent, _, _| {
                s.flight_input("", false, e.modifiers.shift);
            }))
            .on_mouse_move(cx.listener(Self::motion))
            .on_mouse_up(MouseButton::Left, cx.listener(Self::pointer_up))
            .on_mouse_up(MouseButton::Middle, cx.listener(Self::pointer_up))
            .on_mouse_up(MouseButton::Right, cx.listener(Self::pointer_up))
            .on_mouse_up_out(MouseButton::Right, cx.listener(Self::pointer_up))
            .child(self.header(cx))
            .child(
                div()
                    .flex()
                    .flex_1()
                    .min_h_0()
                    .overflow_hidden()
                    .child(
                        column()
                            .flex_1()
                            .min_w_0()
                            .child(
                                div()
                                    .flex()
                                    .flex_1()
                                    .min_h_0()
                                    .overflow_hidden()
                                    .when(!self.wide, |b| {
                                        b.child(self.hierarchy(cx)).child(self.resize(0, cx))
                                    })
                                    .child(self.scene(cx)),
                            )
                            .when(!self.wide, |b| {
                                b.child(self.resize(2, cx)).child(self.bottom(width, cx))
                            }),
                    )
                    .when(!self.wide, |b| {
                        b.child(self.resize(1, cx)).child(self.inspector(media, cx))
                    }),
            )
            .child(
                row()
                    .h(px(27.))
                    .flex_none()
                    .gap_2()
                    .px_3()
                    .text_size(px(11.))
                    .bg(rgb(0x212327))
                    .child(div().size(px(7.)).rounded_full().bg(rgb(if self.failed {
                        RED
                    } else if self.loading {
                        GOLD
                    } else {
                        GREEN
                    })))
                    .child(
                        label(&self.status, if self.failed { RED } else { SOFT })
                            .flex_1()
                            .truncate(),
                    )
                    .child(label(&self.stats, SOFT).truncate())
                    .child(divider())
                    .child(label(format!("{}   ·   D3D11", self.doc.device), MUTED).truncate()),
            )
    }
}
