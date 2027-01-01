use super::*;
#[path = "project_browser.rs"]
mod browser;
#[path = "debug_panel.rs"]
mod debug_panel;
#[path = "performance_panel.rs"]
mod performance_panel;
impl Studio {
    fn select_asset(&mut self, index: Option<usize>) {
        if index.is_some() {
            if self.hold_world_draft() { return; }
            self.exit_world();
        }
        self.session.assets.shortcuts.folder_selected = false;
        self.session.text = None;
        self.session.models.select_parent();
        self.session.selected_asset = index;
        if self.selected_file().is_some() {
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
        let on_folder = folder.is_some();
        if let Some(path) = folder {
            self.session.assets.embedded = false;
            self.session.assets.go(path);
            self.session.assets.shortcuts.folder_selected = true;
            self.session.selected_asset = None;
        }
        let menu = if self.selected_file().is_some() || (on_folder && self.asset_target().is_some()) {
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
                    .child(label(if kind == project::NewAsset::Rename { "确定" } else { "创建" }, TEXT))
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
        let failed = (!self.loading && self.failed) || self.disconnected;
        let title = if self.disconnected {
            "渲染进程已关闭".to_owned()
        } else if failed {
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
                d.child(
                    row()
                        .gap_2()
                        .when(self.disconnected, |r| {
                            r.child(button(
                                "reset",
                                "重启渲染器",
                                Action::RestartBridge,
                                true,
                                cx,
                            ))
                        })
                        .child(button("history", "项目中心", Action::Hub, false, cx)),
                )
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

    fn scene(&self, width: f32, cx: &mut Context<Self>) -> Div {
        use toolbar::{control, group};
        let surface = self.viewport.clone();
        let ready = self.has_frame && !self.loading;
        let game_input = self.accepts_game_input().then(|| (self.focus.clone(), cx.entity()));
        let s = &self.session;
        let companion = s.can_preview_camera() && self.benchmark.is_none() && !s.views.failed;
        let quad = companion && s.can_edit_views() && s.views.quad;
        let pip = companion && !quad && !self.display.clean && s.views.info.preview && !s.views.dismissed && s.views.info.camera.is_some();
        let floating = ready && !quad && !s.game && s.world.mode.is_none() && !s.layout.toolbar_docked && self.benchmark.is_none() && width >= 558.;
        let mut tabs = row()
            .id("view-tabs")
            .h(px(30.))
            .flex_none()
            .bg(rgb(BLACK))
            .child(tab("scene", "关卡视口", Action::View(false), !s.game, cx))
            .child(tab("game", "游戏", Action::View(true), s.game, cx))
            .child(div().flex_1());
        let mut left = row().gap(px(4.)).occlude();
        let mut right = row().gap(px(4.)).occlude();
        let device = s.game.then_some(s.layout);
        if s.game {
            left = left.child(icon("camera", SOFT, 14.))
                .when(width > 730., |b| b.child(label("主摄像机", TEXT)))
                .child(group().child(toolbar::menu(layout::DEVICES[s.layout.device].0, Menu::Device, false, cx)))
                .when(s.layout.device > 0, |b| b.child(group().child(
                    toolbar::menu(layout::ZOOMS[s.layout.zoom].0, Menu::Zoom, false, cx))));
            if s.playing && !s.paused && width >= 720. {
                let tip = if s.game_released { "单击游戏画面恢复控制" } else { "Shift+F1 释放鼠标" };
                left = left.child(label(tip, SOFT).ml_2());
            }
            right = right.child(group()
                .child(control("focus", "安全区", Action::SafeArea, s.layout.safe_area, true, cx))
                .child(control("eye", "实时", Action::Live, self.live, true, cx)));
        } else if let Some(mode) = s.world.mode {
            let (_,title,icon_name) = s.world.brush(mode);
            tabs = tabs
                .child(icon(mode.icon(),BLUE,15.)).child(label(mode.title(),BLUE).mx_1())
                .child(button("close","退出",Action::Tool(Tool::Move),false,cx))
                .child(divider());
            left = left.child(group()
                .child(control("camera", if s.ortho {"正交"} else {"透视"},Action::Projection,s.ortho,true,cx))
                .child(control("wire","",Action::Wire,self.display.mode == view_tools::Mode::Wire,true,cx))
                .child(control("grid","",Action::Grid,self.grid,true,cx))
                .child(control("snap","",Action::Snap,s.snap,true,cx)))
                .child(divider()).child(icon(icon_name,GOLD,15.)).child(label(title,TEXT));
            right = right.when(width>=480., |r| r
                .child(toolbar::menu(layout::SPEEDS[s.layout.speed_index].0,Menu::CameraSpeed,false,cx)))
                .child(group().child(control("focus","聚焦",Action::Focus,false,true,cx)));
        } else {
            let mut tools = group();
            for (tool, symbol) in [
                (Tool::Pan, "hand"),
                (Tool::Move, "move"),
                (Tool::Rotate, "rotate"),
                (Tool::Scale, "scale"),
            ] {
                tools = tools.child(control(
                    symbol,
                    "",
                    Action::Tool(tool),
                    s.tool == tool,
                    true,
                    cx,
                ));
            }
            let mut axes = group();
            for (index, axis) in ["X", "Y", "Z"].into_iter().enumerate() {
                axes = axes.child(control(
                    "",
                    axis,
                    Action::Axis(index),
                    s.axis == Some(index),
                    !s.playing,
                    cx,
                ));
            }
            let flat = s.before_2d.is_some();
            let compact = width < 735.;
            let mode = self.display.mode;
            // Leave the top right corner to the engine's orientation gizmo.
            let mut camera = group();
            if s.can_edit_views() {
                camera = camera.child(toolbar::menu(if width < 540. {""} else {view_tools::view_title(s)},
                    Menu::ViewCamera, false, cx));
                if s.views.info.can_restore && width >= 820. {
                    camera = camera.child(control("back_to_view", "返回",
                        Action::ViewTool(view_tools::Command::Back), true, true, cx));
                }
            } else if !flat {
                camera = camera.child(control("camera", view_tools::view_title(s), Action::Projection, s.ortho, true, cx));
            }
            let mut display = group();
            if s.playing {
                display = display.child(control("wire", mode.title(), Action::Wire, mode == view_tools::Mode::Wire, true, cx));
            } else {
                display = display.child(toolbar::menu(if compact {""} else {mode.title()}, Menu::ViewShading, false, cx));
                if width >= 470. {
                    let show = if self.display.clean {"纯净"} else if compact {""} else {"显示"};
                    display = display.child(toolbar::menu(show, Menu::ViewShow, false, cx))
                        .child(toolbar::menu(if compact {""} else {"构图"}, Menu::ViewComposition, false, cx));
                }
            }
            left = left.child(camera.child(control("", "2D", Action::PlaneView, flat, true, cx)))
                .child(display.child(control("realtime", if compact { "" } else { "实时" }, Action::Live, self.live, true, cx)));
            right = right.child(tools)
                .child(group()
                    .child(control("grid", "", Action::Grid, self.grid, true, cx))
                    .child(control("snap", "", Action::Snap, s.snap, !s.playing, cx))
                    .when(!s.playing && width >= 510., |g| g.child(toolbar::menu("", Menu::SnapSteps, false, cx))));
            if companion && width >= 556. {
                if !flat {
                    tabs=tabs.child(button("layout", if width>=805. {"四视图"} else {""},
                        Action::EditView(views::Command::Quad),quad,cx));
                }
                if pip {
                    tabs=tabs.child(button("camera",if s.views.info.pinned {"已固定"} else {"固定"},
                        Action::EditView(views::Command::Pin),s.views.info.pinned,cx))
                        .child(button("close","",Action::EditView(views::Command::Dismiss),false,cx));
                } else if !quad && !self.display.clean && s.views.info.camera.is_some() {
                    tabs=tabs.child(button("camera","预览",Action::EditView(views::Command::Show),false,cx));
                }
                if !flat || s.views.info.camera.is_some() { tabs=tabs.child(divider()); }
            }
            if width >= (if pip { 835. } else { 716. }) {
                tabs = tabs
                    .child(button("", if s.local_axes { "局部" } else { "全局" }, Action::LocalAxes, s.local_axes, cx))
                    .child(button("", if s.center_pivot { "中心" } else { "轴心" }, Action::Pivot, s.center_pivot, cx))
                    .child(divider());
            }
            if width >= 745. && !s.hidden.is_empty() {
                tabs = tabs.child(button("eye", "恢复", Action::ShowAll, true, cx));
            }
            tabs = tabs.child(axes)
                .child(divider())
                .child(toolbar::menu(layout::SPEEDS[s.layout.speed_index].0, Menu::CameraSpeed, false, cx))
                .child(button("focus", "", Action::Focus, false, cx))
                .child(button("home", "", Action::Home, false, cx))
                .child(divider());
        }
        tabs = tabs.child(button("expand", "", Action::Expand, self.wide, cx))
            .child(toolbar::menu("", Menu::ViewOptions, false, cx));

        let cutouts = std::rc::Rc::new(std::cell::Cell::new([Bounds::<Pixels>::default(); 2]));
        let measured = cutouts.clone();
        let toolbar = cutouts.clone();
        let drop_exclusions = cutouts.clone();
        let shape_toolbar = cutouts.clone();
        let shape_drop = cutouts.clone();
        let view = div()
            .size_full()
            .child(
                canvas(
                    |_, _, _| (),
                    move |bounds, _, window, cx| {
                        let bounds = device.map_or(bounds, |layout| layout.game_bounds(bounds));
                        surface.arrange(bounds, window.scale_factor(), ready, cutouts.get(),
                            device.map(|d| (layout::DEVICES[d.device].1, d.safe_area)));
                        if !quad { surface.single_view(bounds,window.scale_factor(),ready && pip); }
                        if let Some((focus, view)) = game_input {
                            window.handle_input(&focus, gpui::ElementInputHandler::new(bounds, view), cx);
                        }
                    },
                )
                .size_full(),
            )
            .when(!ready, |d| d.child(self.loading_view(cx)))
            .on_drag_move::<ShapeDrag>(cx.listener(move |s, e: &gpui::DragMoveEvent<ShapeDrag>, _, cx| {
                if s.session.world.mode.is_some() || shape_toolbar.get().iter().any(|r| r.contains(&e.event.position)) {
                    s.cancel_placement();
                } else {
                    s.place_shape(e.drag(cx).0, e.event.position, e.event.modifiers.control, false);
                }
            }))
            .on_drop(cx.listener(move |s, shape: &ShapeDrag, w, cx| {
                let point = w.mouse_position();
                if s.session.world.mode.is_some() || shape_drop.get().iter().any(|r| r.contains(&point)) {
                    s.cancel_placement();
                } else {
                    s.place_shape(shape.0, point, w.modifiers().control, true);
                }
                cx.notify();
            }))
            .on_drag_move::<AssetDrag>(cx.listener(move |s, e: &gpui::DragMoveEvent<AssetDrag>, w, cx| {
                if e.event.pressed_button != Some(MouseButton::Left) {
                    cx.stop_active_drag(w);
                    s.cancel_placement();
                } else if s.session.world.mode.is_some() || toolbar.get().iter().any(|r| r.contains(&e.event.position)) {
                    s.cancel_placement();
                } else {
                    let asset = e.drag(cx);
                    s.place_part(&asset.0, asset.1.as_ref(), e.event.position, e.event.modifiers.control, false);
                }
            }))
            .on_drop(cx.listener(move |s, asset: &AssetDrag, w, cx| {
                let point = w.mouse_position();
                if s.session.world.mode.is_some() || drop_exclusions.get().iter().any(|r| r.contains(&point)) {
                    s.cancel_placement();
                } else {
                    s.place_part(&asset.0, asset.1.as_ref(), point, w.modifiers().control, true);
                }
                cx.notify();
            }))
            .on_mouse_down(MouseButton::Left, cx.listener(Self::pointer_down))
            .on_mouse_down(MouseButton::Right, cx.listener(Self::pointer_down))
            .on_mouse_down(MouseButton::Middle, cx.listener(Self::pointer_down))
            .when(s.game, |d| d
                .on_mouse_down_out(cx.listener(|s, _, _, cx| {
                    s.release_game_input();
                    cx.notify();
                }))
                .on_mouse_down(MouseButton::Navigate(gpui::NavigationDirection::Back), cx.listener(Self::pointer_down))
                .on_mouse_down(MouseButton::Navigate(gpui::NavigationDirection::Forward), cx.listener(Self::pointer_down)))
            .on_scroll(cx.listener(|s, e: &ScrollEvent, _, _| {
                if s.viewport.over_preview(e.position) {return;}
                if s.session.game {
                    s.game_scroll(e);
                } else if s.has_frame && !s.loading && !s.session.world.drawing() {
                    s.world_leave();
                    s.session.context_click = None;
                    let delta = f32::from(e.delta.pixel_delta(px(16.)).y) * 0.015;
                    s.viewport.post(json!({"op":"zoom","delta":delta}));
                }
            }));
        let stage = div().relative().flex_1().min_h_0().child(view);
        let stage = if quad {self.four_views(stage,ready,cx)} else {stage};
        let shell = column().flex_1().min_w_0().bg(rgb(BLACK)).child(tabs);
        if floating {
            let cluster = |tools: Div| tools.absolute().top(px(8.)).rounded(px(5.))
                .p(px(2.)).bg(rgb(EDGE));
            shell.child(stage
                .child(cluster(left).left(px(8.)))
                .child(cluster(right).right(px(108.)))
                .on_children_prepainted(move |children, _, _| {
                    if let [_, a, b] = children.as_slice() { measured.set([*a, *b]); }
                }))
        } else {
            shell
                .child(row().h(px(36.)).flex_none().px(px(6.)).bg(rgb(PANEL))
                    .child(left).child(div().flex_1()).child(right))
                .child(stage)
        }
    }

    fn bottom(&self, width: f32, cx: &mut Context<Self>) -> Div {
        let console = self.session.console;
        let profiling = self.session.profiling;
        let logs = &self.session.logs;
        let mut bar = row()
            .h(px(30.))
            .bg(rgb(BLACK))
            .flex_none()
            .child(dock_handle(layout::Panel::Drawer, cx)
                .id("drawer-grip").px(px(5.))
                .tooltip(|_, cx| cx.new(|_| Hint("拖到底边铺满宽度，拖到视口则停靠在视口下方")).into())
                .child(icon("grip", MUTED, 15.)))
            .child(tab(
                "directory",
                "内容浏览器",
                Action::Bottom(false),
                !console && !profiling,
                cx,
            ))
            .child(tab(
                "console",
                "输出日志",
                Action::Bottom(true),
                console && !profiling,
                cx,
            ))
            .when(logs.iter().any(|l| l.failed), |b| b.child(icon("info", RED, 13.)))
            .child(tab("profile", "帧分析", Action::Profiler, profiling, cx));
        let panel = column()
            .h(px(self.session.bottom))
            .flex_none()
            .overflow_hidden()
            .bg(rgb(PANEL));
        if profiling {
            let reviewing = self.session.review.is_some();
            bar = bar
                .child(div().flex_1())
                .child(label("导出 CSV", BLUE).id("frames-csv").px(px(8.)).cursor_pointer()
                    .on_click(cx.listener(|s,_,_,cx|{
                        if let Some(p)=s.session.profile.as_ref() {
                            match p.save_frames() {
                                Ok(path)=>cx.reveal_path(&path),
                                Err(error)=>s.error(&error.to_string())
                            }
                        }
                    })))
                .child(label(if reviewing {"返回现场"} else if self.session.profile.as_ref().is_some_and(|p|p.selected.is_some()) {"恢复实时"} else {"锁定当前"}, GREEN)
                    .id("frames-live").px(px(6.)).cursor_pointer().on_click(cx.listener(|s,_,_,cx|{
                        if s.session.review.is_some() {
                            s.session.close_review();
                            s.viewport.post(json!({"op":"profile","value":true}));
                        } else if let Some(p)=s.session.profile.as_mut(){
                            s.session.perf.armed=None;
                            if p.selected.is_some() { p.selected=None; } else { p.freeze(); }
                        }
                        cx.notify();
                    })))
                .child(button("close", "", Action::Profiler, false, cx));
            let panel = panel.child(bar);
            if self.session.perf.diagnostics.is_some() {
                return panel.child(self.diagnostics_panel(cx));
            }
            if self.session.perf.inspection.is_some() {
                return panel.child(self.inspection_panel(cx));
            }
            let panel=panel.child(self.profile_toolbar(width,cx)).child(self.performance_toolbar(cx));
            let Some(p) = &self.session.profile else {
                return panel.child(label("正在采集帧间隔…", SOFT).p_3());
            };
            let max = p.samples.iter().copied().fold(0.0, f64::max);
            let limit=self.session.perf.limit();
            let slow = p.samples.iter().filter(|&&n| n > limit).count();
            let ecs = p.ecs.as_ref().filter(|_| self.session.playing || reviewing).map(|e| {
                format!(
                    "ECS 脚本实体 {}（含禁用）    Fixed {}    Update {}    Late {}    运动组件 {}",
                    e.entities, e.fixed_update, e.update, e.late_update, e.motion_components
                )
            });
            let batch = p.batch.as_ref().filter(|_| self.session.playing || reviewing).map(|b| {
                format!(
                    "可批处理 {} 项    上帧计算 {} 行（并行 {}）    回退 {} 行    主线程收尾 {} 次",
                    b.kernels, b.evaluated, b.parallel_rows, b.replayed, b.main_thread_calls
                )
            });
            let selected = p.selected.and_then(|i| p.timeline.get(i));
            let rendering = selected.or_else(|| p.timeline.last()).and_then(|f| f.render_stats.as_ref()).map(|r| {
                format!(
                    "渲染 ECS    实体 {}    同步变换 {}    重算法线矩阵 {}    实例绘制 {} 个对象    绘制 {} 次    姿态上传 {} 次 / {} B    实例上传 {} 次    阴影测试 {}    副相机 {}",
                    r.entities, r.transform_updates, r.normal_updates, r.instanced_objects, r.draw_calls,
                    r.detail.pose_uploads,r.detail.pose_upload_bytes,r.detail.instance_uploads,r.detail.local_shadow_tests,r.detail.capture_updates
                )
            });
            let cpu=selected.or_else(||p.timeline.last()).and_then(|f|f.render_stats.as_ref()).and_then(|r|r.detail.render_cpu());
            let overview=p.memory_text();
            let scene=self.session.review.as_ref().map_or(&self.doc.name,|r|&r.scene);
            let comparison=self.session.perf.compare.as_ref().map(|base|p.compare_text(scene,base));
            let breakdown=selected.or_else(||p.timeline.last()).map(FrameSample::breakdown);
            let rows = 3 + u8::from(ecs.is_some()) + u8::from(batch.is_some())
                + u8::from(overview.is_some()) + u8::from(comparison.is_some()) + u8::from(breakdown.is_some())
                + u8::from(rendering.is_some()) + u8::from(cpu.is_some()) + u8::from(p.resources.is_some());
            let (line, gap) = if rows >= 7 && self.session.bottom < 206. {
                (15., 1.)
            } else if rows >= 6 { (16., 2.) } else { (20., 4.) };
            // The tab bar and vertical padding sit outside the chart and text rows.
            let min_body = 16. + (line + gap) * f32::from(rows) + 42.;
            let body_height = (self.session.bottom - 84.).max(min_body);
            let chart_height = body_height - 16. - (line + gap) * f32::from(rows);
            let scale = chart_height as f64 / max.max(limit);
            let summary = format!(
                "{:.1} FPS    均值 {:.2} ms    P95 {:.2} ms    峰值 {:.2} ms    超过 {limit:.2} ms  {}/{}",
                1000. / p.mean.max(0.001),
                p.mean,
                p.p95,
                max,
                slow,
                p.samples.len()
            );
            let details = if let Some(f)=selected {
                let allocated = f.step_bytes.map(|n| format!("    模拟线程分配 {n} B")).unwrap_or_default();
                format!("#{}  {:.2} ms{allocated}    加载 {:.2}    固定步与物理 {:.2}    脚本与界面导航 {:.2}    动画 {:.2}    组件 {:.2}    渲染提交 {:.2}    呈现等待 {:.2}",
                    f.id,p.samples[p.selected.unwrap()],f.step.loading,f.step.physics,f.step.scripts,f.step.animation,f.step.components,f.submit,f.present)
            } else {format!(
                "CPU    模拟 {:.2} ms    渲染与呈现等待 {:.2} ms    最近 {} 帧{}",
                p.simulation,
                p.render,
                p.samples.len(), p.timeline.iter().filter_map(|f|f.step_bytes).max()
                    .map(|n|format!("    模拟线程分配峰值 {n} B")).unwrap_or_default()
            )};
            let timing = selected.map_or(p.gpu.as_ref(), |f| f.gpu.as_ref());
            let gpu = match timing {
                Some(t) => format!(
                    "GPU    {} {:.2} ms    阴影 {:.2}    不透明与天空 {:.2}    透明 {:.2}    后处理 {:.2}    界面与粒子 {:.2}",
                    if selected.is_some() {"所选帧"} else {"最近一帧"}, t.total, t.shadows, t.opaque, t.transparent, t.post, t.overlay
                ),
                None => "GPU    查询尚未返回或未采集到该帧的时间戳".to_string(),
            };
            let gpu_tip = if let Some(GpuTiming {
                scene_setup_and_reflections: Some(setup), geometry: Some(geometry),
                deferred_lighting: Some(lighting), sky_and_opaque_passes: Some(sky), ..
            }) = timing {
                format!("{gpu}\n不透明与天空明细（ms）   准备与反射 {setup:.2}    几何 {geometry:.2}    延迟光照 {lighting:.2}    天空与扩展 {sky:.2}    副相机 {:.2}",timing.and_then(|t|t.captures).unwrap_or_default())
            } else { gpu.clone() };
            let resources = p.resources.as_ref().map(|r| {
                let mib = |n: u64| n as f64 / 1_048_576.;
                let usage = match (r.local_usage, r.local_budget) {
                    (Some(used), Some(budget)) => {
                        format!("进程显存 {:.1} / {:.0} MiB    ", mib(used), mib(budget))
                    }
                    _ => String::new(),
                };
                format!(
                    "{}场景资源估算 {:.1} MiB    网格 {}    贴图 {}    局部光 {}    投影灯 {}    每块 {:.1} 盏    超限 {}",
                    usage, mib(r.estimated_bytes), r.meshes, r.textures,
                    p.lights.unwrap_or(0), p.shadowed.unwrap_or(0),
                    p.tile_mean.unwrap_or_default(), p.omitted.unwrap_or_default()
                )
            });
            return panel.child(div().id("profile-data").flex_1().min_h_0().overflow_y_scroll().child(
                column()
                    .h(px(body_height))
                    .gap(px(gap))
                    .line_height(px(line))
                    .p(px(8.))
                    .child(row().gap_3().child(label(summary.clone(), TEXT).id("frame-averages").truncate()
                        .tooltip(move |_, cx| cx.new(|_| FieldHint(summary.clone())).into()))
                        .when_some(p.selected_summary(), |b, summary| b.child(
                            label(summary.clone(), GOLD).id("selected-frame-summary").truncate()
                                .tooltip(move |_, cx| cx.new(|_| FieldHint(summary.clone())).into())
                        )))
                    .child(
                        row()
                            .bg(rgb(BLACK))
                            .items_end()
                            .flex_1()
                            .gap(px(1.))
                            .overflow_hidden()
                            .children(p.samples.iter().enumerate().map(|(i,&t)| {
                                let hint=if reviewing {"单击回看此帧"} else {"单击锁定或释放"};
                                let tip=format!("{}    {:.2} ms    {hint}",p.timeline.get(i).map(|f|format!("#{}",f.id)).unwrap_or_default(),t);
                                div().id(("frame-bar",i)).cursor_pointer().flex_1().h(px((t * scale).max(4.) as f32))
                                .tooltip(move |_,cx| cx.new(|_|FieldHint(tip.clone())).into())
                                .on_click(cx.listener(move |s,_,_,cx|{
                                    if let Some(p)=s.session.profile.as_mut() && i<p.timeline.len() {
                                        s.session.perf.armed=None;
                                        p.selected=if !reviewing && p.selected==Some(i){None}else{Some(i)};
                                    }
                                    cx.notify();
                                })).bg(rgb(
                                    if p.selected==Some(i) { TEXT } else if t > limit {
                                        RED
                                    } else if t > limit*0.85 {
                                        GOLD
                                    } else {
                                        ACTIVE
                                    },
                                ))
                            })),
                    )
                    .when_some(comparison,|b,s| b.child(performance_panel::info("profile-compare",s,GOLD)))
                    .child(label(details.clone(), SOFT).id("frame-details").truncate().text_size(px(12.))
                        .tooltip(move |_,cx| cx.new(|_|FieldHint(details.clone())).into()))
                    .when_some(breakdown,|b,s| b.child(performance_panel::info("profile-extra",s,TEXT)))
                    .when_some(cpu,|b,s| b.child(performance_panel::info("profile-render-cpu",s,TEXT)))
                    .when_some(overview,|b,s| b.child(performance_panel::info("profile-memory",s,GREEN)))
                    .when_some(ecs, |b, s| b.child(label(s, SOFT).truncate().text_size(px(12.))))
                    .when_some(batch, |b, s| {
                        let tip = format!("{s}\n可批处理项按挂载的脚本回调计数，不含单句运动组件。回退表示改用原回调，主线程收尾统计批量计算后调用函数的次数。");
                        b.child(label(s, SOFT).id("batch-stats").truncate().text_size(px(12.))
                            .tooltip(move |_, cx| cx.new(|_| FieldHint(tip.clone())).into()))
                    })
                    .when_some(rendering, |b, s| {
                        let tip = format!("{s}\n渲染实体包括激活的网格、二维图形、绳索和局部灯光。变换和法线矩阵按本帧更新的三维网格对象计数。");
                        b.child(label(s, SOFT).id("render-ecs-stats").truncate().text_size(px(12.))
                            .tooltip(move |_, cx| cx.new(|_| FieldHint(tip.clone())).into()))
                    })
                    .child(label(gpu, BLUE).id("gpu-stage-details").truncate().text_size(px(12.))
                        .tooltip(move |_, cx| cx.new(|_| FieldHint(gpu_tip.clone())).into()))
                    .when_some(resources, |b, s| b.child(label(s.clone(), SOFT).id("resource-details").truncate().text_size(px(12.))
                        .tooltip(move |_, cx| cx.new(|_| FieldHint(s.clone())).into()))),
            ));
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
                .when(width > 780. && logs.iter().any(|l| l.location.is_some()), |b| {
                    b.child(label("双击诊断定位源码", MUTED).mr_2())
                })
                .when(!self.session.playing, |b| b.child(button("script", "检查脚本 F6", Action::Diagnose, false, cx)))
                .child(button("trash", "清空", Action::Clear, false, cx))
                .child(button("collapse", "", Action::ToggleDrawer(true), false, cx));
            let visible = self.session.log_view.visible(logs);
            let filters = self.console_filters(width, visible.len(), cx);
            let mut messages = column().when(visible.is_empty(), |b|
                b.child(label(if logs.is_empty() { "暂无日志" } else { "没有匹配的日志，请调整筛选条件。" }, MUTED).p_3()));
            for (i, (entry, count)) in visible.into_iter().enumerate() {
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
                        .child(div().flex_1().min_w_0().text_color(rgb(color)).child(line.clone()))
                        .when(count > 1, |b| b.child(label(format!("×{count}"), GOLD).flex_none()))
                        .when_some(entry.location.clone(), |b,(path, line)| b.child(
                            label("预览", BLUE).id(("log-open",i)).px_1().flex_none()
                                .on_mouse_down(MouseButton::Left,cx.listener(move |s,_,_,cx|{
                                    cx.stop_propagation();
                                    s.show_source(path.clone(),line);
                                    cx.notify();
                                }))))
                        .child(label("复制", MUTED).id(("log-copy",i)).px_1().flex_none()
                            .hover(|b| b.text_color(rgb(BLUE)))
                            .on_mouse_down(MouseButton::Left,cx.listener({
                                let text = message.clone();
                                move |s,_,_,cx| {
                                    cx.stop_propagation();
                                    cx.write_to_clipboard(gpui::ClipboardItem::new_string(text.clone()));
                                    s.status="已复制日志。".into();
                                    s.failed=false;
                                    cx.notify();
                                }
                            })))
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
            panel.child(bar).child(filters).child(
                div()
                    .id("logs")
                    .flex_1()
                    .min_h_0()
                    .overflow_y_scroll()
                    .child(messages),
            )
        } else {
            bar = bar.child(div().flex_1())
                .child(self.project_menu("dots", Menu::ProjectOptions, "内容浏览器选项", cx))
                .child(button("collapse", "", Action::ToggleDrawer(false), false, cx));
            panel.child(bar).child(self.browser(width, cx))
        }
    }

    fn resize(&self, index: u8, cx: &mut Context<Self>) -> AnyElement {
        let vertical = matches!(index, 0 | 2);
        div()
            .id(("resize", index as usize))
            .flex_none()
            .bg(rgb(EDGE))
            .hover(|b| b.bg(rgb(ACTIVE)))
            .when(vertical, |b| {
                b.h(px(4.)).cursor(CursorStyle::ResizeUpDown)
            })
            .when(!vertical, |b| {
                b.w(px(4.)).cursor(CursorStyle::ResizeLeftRight)
            })
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(move |s, e: &MouseDownEvent, _, _| {
                    let a = &mut s.session;
                    let pos = if vertical {
                        e.position.y
                    } else {
                        e.position.x
                    };
                    a.resize = Some((
                        index,
                        pos.into(),
                        [a.outliner, a.right, a.bottom, a.assets.tree.width, 0., a.layout.tree_width][index as usize],
                    ));
                }),
            )
            .into_any_element()
    }
}

impl Render for Studio {
    fn render(&mut self, w: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
        let size = w.viewport_size();
        let height = f32::from(size.height) - if self.recovery_prompt.is_some() { 32. } else { 0. };
        self.session.fit_panels(size.width.into(), height);
        let layout = self.session.layout;
        let width = f32::from(size.width) - if self.wide { 0. } else { self.session.side_width() };
        let drawer_width = if layout.full_drawer { size.width.into() } else { width };
        let docked = !self.wide && !self.session.drawer_closed;
        self.session.assets.tree.width = self.session.assets.tree.width.min((drawer_width - 226.).max(120.));
        self.session.assets.ensure_index(cx);
        self.sync_model_inspector(w, cx);
        let environment = std::mem::take(&mut self.session.reveal_environment).then(|| {
            let anchor = gpui::ScrollAnchor::for_handle(self.inspector.clone());
            anchor.scroll_to(w, cx);
            w.on_next_frame(|window, _| window.refresh());
            anchor
        });
        let media = self
            .selected_media()
            .filter(|_| !self.loading && !self.wide && self.session.world.mode.is_none() && self.session.pinned_inspector.is_none());
        if media.is_none() {
            self.viewport.hide_preview();
        }
        let mut workspace = div().flex().flex_1().min_h_0().overflow_hidden();
        let middle = column().flex_1().min_w_0()
            .child(self.scene(width, cx))
            .when(docked && !layout.full_drawer, |b| {
                b.child(self.resize(2, cx)).child(self.bottom(width, cx))
            });
        if self.wide {
            workspace = workspace.child(middle);
        } else {
            let tree = self.hierarchy(cx);
            let details = self.inspector(media, environment, cx);
            let side = column().w(px(self.session.right)).flex_none();
            if layout.split() {
                let tree = column().w(px(layout.tree_width)).flex_none().child(tree);
                let details = side.child(details);
                let (left, a, right, b) = if layout.tree_left {
                    (tree, 5, details, 1)
                } else {
                    (details, 1, tree, 5)
                };
                workspace = workspace.child(left).child(self.resize(a, cx))
                    .child(middle).child(self.resize(b, cx)).child(right);
            } else {
                let (top, below) = if layout.details_first { (details, tree) } else { (tree, details) };
                let side = side.child(top).child(self.resize(0, cx)).child(below);
                let (left, right) = if layout.details_left { (side, middle) } else { (middle, side) };
                workspace = workspace.child(left).child(self.resize(1, cx)).child(right);
            }
        }
        let docking = self.session.docking.and_then(|drag| drag.target);
        column()
            .size_full()
            .bg(rgb(BLACK))
            .text_color(rgb(TEXT))
            .text_size(px(12.))
            .font_family("Microsoft YaHei UI")
            .track_focus(&self.focus)
            .on_drop(cx.listener(|s, files: &gpui::ExternalPaths, w, cx| {
                if let [path] = files.paths() {
                    s.open_asset(path, w, cx);
                } else {
                    s.error("请一次拖入一个场景、项目或模型。");
                }
                cx.notify();
            }))
            .on_key_down(cx.listener(Self::key))
            .on_key_up(cx.listener(Self::key_up))
            .on_modifiers_changed(cx.listener(|s, e: &gpui::ModifiersChangedEvent, w, cx| {
                s.refresh_world_hover(w,e.modifiers,cx);
                s.flight_input("", false, e.modifiers.shift);
                s.game_modifiers();
            }))
            .on_mouse_move(cx.listener(Self::motion))
            .on_mouse_up(MouseButton::Left, cx.listener(Self::pointer_up))
            .on_mouse_up(MouseButton::Middle, cx.listener(Self::pointer_up))
            .on_mouse_up(MouseButton::Right, cx.listener(Self::pointer_up))
            .on_mouse_up(MouseButton::Navigate(gpui::NavigationDirection::Back), cx.listener(Self::pointer_up))
            .on_mouse_up(MouseButton::Navigate(gpui::NavigationDirection::Forward), cx.listener(Self::pointer_up))
            .on_mouse_up_out(MouseButton::Left, cx.listener(Self::pointer_up))
            .on_mouse_up_out(MouseButton::Middle, cx.listener(Self::pointer_up))
            .on_mouse_up_out(MouseButton::Navigate(gpui::NavigationDirection::Back), cx.listener(Self::pointer_up))
            .on_mouse_up_out(MouseButton::Navigate(gpui::NavigationDirection::Forward), cx.listener(Self::pointer_up))
            .on_mouse_up_out(MouseButton::Right, cx.listener(Self::pointer_up))
            .child(self.header(w.is_maximized(), cx))
            .when_some(self.recovery_prompt.as_ref(), |col, offer| {
                col.child(
                    row()
                        .h(px(32.))
                        .flex_none()
                        .gap_2()
                        .px_3()
                        .bg(rgb(0x3a2f1e))
                        .border_b_1()
                        .border_color(rgb(GOLD))
                        .child(icon("history", GOLD, 15.))
                        .child(
                            label(
                                format!(
                                    "检测到比当前场景更新的自动备份（{}），是否恢复未保存的进度？",
                                    offer.label
                                ),
                                TEXT,
                            )
                            .flex_1()
                            .truncate(),
                        )
                        .child(button(
                            "history",
                            "恢复备份",
                            Action::RecoverLatest,
                            true,
                            cx,
                        ))
                        .child(button(
                            "open",
                            "全部备份…",
                            Action::RestoreBackup,
                            false,
                            cx,
                        ))
                        .child(button(
                            "close",
                            "忽略",
                            Action::DismissRecovery,
                            false,
                            cx,
                        )),
                )
            })
            .child(workspace)
            .when(docked && layout.full_drawer, |b| {
                b.child(self.resize(2, cx)).child(self.bottom(drawer_width, cx))
            })
            .child(
                row()
                    .h(px(30.))
                    .flex_none()
                    .gap(px(6.))
                    .px(px(5.))
                    .border_t_1().border_color(rgb(EDGE))
                    .bg(rgb(PANEL))
                    .child(button("drawer", "内容抽屉", Action::ToggleDrawer(false),
                        docked && !self.session.profiling && !self.session.console, cx))
                    .child(button("console", "输出日志", Action::ToggleDrawer(true),
                        docked && !self.session.profiling && self.session.console, cx))
                    .child(divider())
                    .when_some(docking, |bar, target| bar
                        .child(icon("layout", BLUE, 16.))
                        .child(label(format!("{}    ·    松开停靠    Esc 取消", target.caption()), BLUE))
                        .child(divider()))
                    .child(icon("info", if self.failed { RED } else if self.loading { GOLD } else { SOFT }, 14.))
                    .child(
                        label(&self.status, if self.failed { RED } else { SOFT })
                            .flex_1()
                            .truncate(),
                    )
                    .when(self.disconnected, |bar| {
                        bar.child(
                            row()
                                .id("status-restart-bridge")
                                .gap(px(5.))
                                .h(px(21.))
                                .px_2()
                                .rounded(px(3.))
                                .cursor_pointer()
                                .bg(rgb(CURRENT))
                                .hover(|b| b.bg(rgb(HOVER)))
                                .child(icon("reset", 0xa6d2ff, 13.))
                                .child(label("重启渲染器", TEXT))
                                .on_click(cx.listener(|s, _, w, cx| {
                                    s.act(Action::RestartBridge, w, cx);
                                })),
                        )
                    })
                    .when(f32::from(size.width) > 1240., |bar| {
                        bar.child(label(&self.stats, SOFT).text_size(px(11.)).truncate())
                            .child(divider())
                    })
                    .child(icon(if self.doc.dirty() { "save" } else { "check" },
                        if self.doc.dirty() { GOLD } else { GREEN }, 14.))
                    .child(label(if self.doc.dirty() { "未保存" } else { "无待保存更改" }, SOFT))
                    .child(divider())
                    .child(label(format!("{}   ·   D3D11", self.doc.device), MUTED).text_size(px(11.)).max_w(px(275.)).truncate()),
            )
    }
}
