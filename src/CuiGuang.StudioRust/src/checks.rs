use super::*;

#[cfg(any(debug_assertions, feature = "test-probes"))]
mod asset_drag;
#[cfg(any(debug_assertions, feature = "test-probes"))]
pub use asset_drag::{asset_clear_probe, asset_source_probe, asset_target_probe};

#[cfg(not(any(debug_assertions, feature = "test-probes")))]
#[inline(always)]
pub fn asset_source_probe(
    _: &Studio, _: Option<&project::Entry>, _: &Context<Studio>,
) -> Option<gpui::AnyElement> {
    None
}

#[cfg(not(any(debug_assertions, feature = "test-probes")))]
#[inline(always)]
pub fn asset_target_probe(
    _: &Studio, _: &document::Property, _: &Context<Studio>,
) -> Option<gpui::AnyElement> {
    None
}

#[cfg(not(any(debug_assertions, feature = "test-probes")))]
pub use asset_target_probe as asset_clear_probe;

pub fn slider_probe(
    studio: &Studio,
    component: &str,
    property: &str,
    cx: &Context<Studio>,
) -> Option<gpui::WeakEntity<Studio>> {
    (studio.check.as_ref().is_some_and(|t| t.editor && t.stage == 70)
        && property == "speed"
        && component == "StudioProbe")
        .then(|| cx.weak_entity())
}

pub fn picker_probe(studio: &Studio, cx: &Context<Studio>) -> Option<gpui::WeakEntity<Studio>> {
    studio
        .check
        .as_ref()
        .is_some_and(|t| t.editor && t.stage == 86)
        .then(|| cx.weak_entity())
}

pub fn anchor_probe(
    studio: &Studio,
    x: usize,
    y: usize,
    cx: &Context<Studio>,
) -> Option<gpui::WeakEntity<Studio>> {
    (x == 2 && y == 2 && studio.check.as_ref().is_some_and(|t| t.editor && t.stage == 121))
        .then(|| cx.weak_entity())
}

// Exercise normal GPUI hit testing, input dispatch and the document command
// after the control's measured geometry is available. Only --check-editor can enter these stages.
pub fn drag_slider(entity: gpui::WeakEntity<Studio>, bounds: Bounds<Pixels>, window: &mut Window) {
    use gpui::{MouseDownEvent, MouseUpEvent, PlatformInput};
    window.on_next_frame(move |window, cx| {
        let ready = entity.update(cx, |s, _| {
            let Some(test) = s.check.as_mut() else {
                return false;
            };
            if !test.editor || test.stage != 70 {
                return false;
            }
            test.stage = 71;
            true
        });
        if !ready.unwrap_or(false) {
            return;
        }
        let button = MouseButton::Left;
        let start = bounds.center();
        let end = gpui::point(bounds.origin.x, start.y);
        window.dispatch_event(
            PlatformInput::MouseDown(MouseDownEvent {
                position: start,
                button,
                click_count: 1,
                ..Default::default()
            }),
            cx,
        );
        window.dispatch_event(
            PlatformInput::MouseMove(MouseMoveEvent {
                position: end,
                pressed_button: Some(button),
                ..Default::default()
            }),
            cx,
        );
        window.dispatch_event(
            PlatformInput::MouseUp(MouseUpEvent {
                position: end,
                button,
                click_count: 1,
                ..Default::default()
            }),
            cx,
        );
    });
}

// Exercise the popup's actual hitboxes before continuing the script attachment check.
pub fn check_picker(entity: gpui::WeakEntity<Studio>, search: Bounds<Pixels>, window: &mut Window) {
    use gpui::{MouseDownEvent, MouseUpEvent, PlatformInput};
    window.on_next_frame(move |window, cx| {
        let ready = entity.update(cx, |s, _| {
            let Some(test) = s.check.as_mut().filter(|t| t.stage == 86) else {
                return false;
            };
            test.stage = 87;
            true
        });
        if !ready.unwrap_or(false) {
            return;
        }
        let status_bar = gpui::point(px(16.), window.viewport_size().height - px(12.));
        for (position, inside) in [(search.center(), true), (status_bar, false)] {
            let button = MouseButton::Left;
            window.dispatch_event(
                PlatformInput::MouseDown(MouseDownEvent {
                    position,
                    button,
                    click_count: 1,
                    ..Default::default()
                }),
                cx,
            );
            window.dispatch_event(
                PlatformInput::MouseUp(MouseUpEvent {
                    position,
                    button,
                    click_count: 1,
                    ..Default::default()
                }),
                cx,
            );
            entity
                .update(cx, |s, _| assert_eq!(s.editing(Field::Component), inside))
                .unwrap();
        }
        entity
            .update(cx, |s, cx| {
                s.open_component_picker();
                cx.notify();
            })
            .unwrap();
    });
}

// Run against the actual anchor button after it has been laid out.
pub fn align_top_right(
    entity: gpui::WeakEntity<Studio>,
    cell: Bounds<Pixels>,
    window: &mut Window,
) {
    use gpui::{Modifiers, MouseDownEvent, MouseUpEvent, PlatformInput};
    window.on_next_frame(move |window, cx| {
        let ready = entity.update(cx, |s, _| {
            let Some(test) = s.check.as_mut().filter(|t| t.stage == 121) else {
                return false;
            };
            test.stage = 122;
            true
        });
        if !ready.unwrap_or(false) {
            return;
        }
        let position = cell.center();
        let modifiers = Modifiers {
            alt: true,
            ..Default::default()
        };
        let button = MouseButton::Left;
        window.dispatch_event(
            PlatformInput::MouseDown(MouseDownEvent {
                button,
                position,
                modifiers,
                click_count: 1,
                ..Default::default()
            }),
            cx,
        );
        window.dispatch_event(
            PlatformInput::MouseUp(MouseUpEvent {
                button,
                position,
                modifiers,
                click_count: 1,
                ..Default::default()
            }),
            cx,
        );
    });
}

pub struct Check {
    pub folder: PathBuf,
    pub stage: usize,
    pub since: std::time::Instant,
    pub expected: Option<Transform>,
    pub peak_rows: usize,
    pub editor: bool,
    pub original_count: usize,
    pub layer_pair: [u8; 2],
    pub original_path: String,
    pub tested_assets: bool,
}

impl Studio {
    fn check_create_material(&mut self) {
        let material = project::NewAsset::Resource(".cgmat");
        self.begin_asset(material);
        self.create_asset(material, "陶瓷".into());
    }

    // Validate the actual protocol in order. Logs and intermediate frames do
    // not count as acknowledgements of structural edits.
    // Use the measured viewport bounds and normal GPUI pointer handlers. The
    // following assertions observe the state returned by the real bridge.
    fn check_world_click(&mut self, offset: f32) {
        let mut position = self.viewport.bounds.get().center();
        position.x += px(offset);
        let button = MouseButton::Left;
        assert!(self.world_press(&gpui::MouseDownEvent {
            position,
            button,
            click_count: 1,
            ..Default::default()
        }));
        assert!(self.session.world.drawing());
        assert!(self.world_release(&gpui::MouseUpEvent {
            position,
            button,
            click_count: 1,
            ..Default::default()
        }));
        assert!(!self.session.world.drawing());
    }

    pub fn verify(&mut self, kind: &str, cx: &mut Context<Self>) {
        let mut test = self.check.take().unwrap();
        if self.failed && !(test.stage == 90 && kind == "diagnostics") {
            let _ = std::fs::write(
                test.folder.join("error.txt"),
                format!("stage {}\n{}", test.stage, self.status),
            );
            std::process::exit(2);
        }
        let file = test.folder.join("roundtrip.cgs");
        let id = self.doc.id;
        let count = self.doc.nodes.len();
        let mut stage = test.stage + 1;
        match (test.stage, kind) {
            (0, "stats") if count > 0 => {
                test.original_count = count;
                let state = self.doc.nodes[id].state;
                test.expected = Some(state);
                self.change(|state| state.values[0] += 0.75);
            }
            (1, "history") => {
                assert!(self.doc.undo && self.doc.dirty);
                self.request(json!({"op":"undo"}));
            }
            (2, "nodeUpdated") if !self.session.busy => {
                assert_eq!(Some(self.doc.nodes[id].state), test.expected);
                assert!(self.doc.redo);
                self.request(json!({"op":"redo"}));
            }
            (3, "nodeUpdated") if !self.session.busy => {
                test.expected.as_mut().unwrap().values[0] += 0.75;
                assert_eq!(Some(self.doc.nodes[id].state), test.expected);
                self.save_copy(file, false);
            }
            (4, "saved") => {
                assert!(!self.doc.dirty);
                self.load_request(json!({"op":"load","path":file}));
            }
            (5, "loaded") => {
                assert_eq!(Some(self.doc.nodes[id].state), test.expected);
                assert_eq!(count, test.original_count);
                if test.editor {
                    self.request(json!({"op":"create","shape":"cube"}));
                } else {
                    self.live = true;
                    self.viewport.post(json!({"op":"live","value":true}));
                    stage = 30;
                }
            }
            (6, "changed") => {
                assert_eq!(count, test.original_count + 1);
                assert!(self.doc.nodes[id].triangles > 0);
                assert_ne!(id, 0);
                test.layer_pair = [self.doc.nodes[id].layer, self.doc.nodes[0].layer];
                self.request(json!({"op":"layer","id":id,"ids":[id,0],"value":(test.layer_pair[0]+1)%32}));
                stage = 280;
            }
            (280..=283, "nodeUpdated") if !self.session.busy => {
                assert_eq!(self.doc.ids(), vec![id, 0]);
                let changed = (test.layer_pair[0]+1)%32;
                let expected = if test.stage % 2 == 0 { [changed; 2] } else { test.layer_pair };
                assert_eq!([self.doc.nodes[id].layer, self.doc.nodes[0].layer], expected);
                if test.stage < 283 {
                    self.request(json!({"op":if test.stage == 281 { "redo" } else { "undo" }}));
                } else {
                    test.expected = Some(self.doc.nodes[0].state);
                    self.request(json!({"op":"reset","id":id,"ids":[id,0]}));
                }
            }
            (284..=287, "nodeUpdated") if !self.session.busy => {
                assert_eq!(self.doc.ids(), vec![id, 0]);
                if test.stage % 2 == 0 {
                    for index in [id, 0] {
                        assert_eq!(self.doc.nodes[index].state.values, [0.,0.,0.,0.,0.,0.,1.,1.,1.]);
                    }
                } else {
                    assert_eq!(Some(self.doc.nodes[0].state), test.expected);
                }
                if test.stage < 287 {
                    self.request(json!({"op":if test.stage == 285 { "redo" } else { "undo" }}));
                } else {
                    self.doc.select(id);
                    self.sync_selection();
                    stage = 7;
                    self.request(json!({"op":"rename","id":id,"name":"校验对象 · Rust"}));
                }
            }
            (7, "changed") => {
                self.doc.set_filter("校验对象".into());
                assert!(self.doc.rows().iter().any(|row| row.0 == id));
                self.doc.set_filter(String::new());
                self.request(json!({"op":"addComponent","id":id,"type":"Rotate"}));
            }
            (8, "changed") => {
                let index = self.doc.nodes[id].components.len() - 1;
                assert!(self.doc.nodes[id].components[index].contains("Rotate"));
                self.request(
                    json!({"op":"property","id":id,"index":index,"name":"Enabled","value":"False"}),
                );
            }
            (9, "changed" | "nodeUpdated") => {
                let fields = &self.doc.nodes[id].properties.last().unwrap().fields;
                assert!(
                    fields
                        .iter()
                        .any(|p| p.name == "Enabled" && p.value == "False")
                );
                test.expected = Some(self.doc.nodes[id].state);
                self.start_play();
                stage = 180;
            }
            (180, "mode") => {
                assert!(self.accepts_game_input());
                self.release_game_input();
                assert!(!self.accepts_game_input());
                let index = self.doc.nodes[id].components.len() - 1;
                self.request(json!({"op":"property","id":id,"index":index,"name":"Enabled","value":true}));
            }
            (181, "nodeUpdated") if !self.session.busy => {
                let fields = &self.doc.nodes[id].properties.last().unwrap().fields;
                assert!(fields.iter().any(|p| p.name == "Enabled" && p.value == "True"));
                self.set_visibility("hide", self.doc.ids());
            }
            (182, "visibility") if self.session.hidden.contains(&id) => {
                assert!(self.doc.nodes[id].state.enabled);
                self.set_visibility("show", self.doc.ids());
            }
            (183, "visibility") if !self.session.hidden.contains(&id) => {
                self.request(json!({"op":"pause"}));
            }
            (184, "mode") => {
                assert!(self.session.paused);
                self.set_axis_value(0, test.expected.unwrap().values[0] + 3., true);
                self.request(json!({"op":"enabled","id":id,"ids":self.doc.ids(),"value":false}));
            }
            (185, "nodeUpdated") if !self.session.busy => {
                assert_eq!(self.doc.nodes[id].state.values[0], test.expected.unwrap().values[0] + 3.);
                assert!(!self.doc.nodes[id].state.enabled);
                self.request(json!({"op":"stop"}));
            }
            (186, "mode") => {
                assert!(!self.session.playing && self.doc.dirty);
                assert_eq!(Some(self.doc.nodes[id].state), test.expected);
                let fields = &self.doc.nodes[id].properties.last().unwrap().fields;
                assert!(fields.iter().any(|p| p.name == "Enabled" && p.value == "False"));
                self.request(json!({"op":"duplicate","id":id}));
                stage = 10;
            }
            (10, "changed") => {
                assert_eq!(count, test.original_count + 2);
                let parent = self
                    .doc
                    .nodes
                    .iter()
                    .position(|n| n.name == "校验对象 · Rust")
                    .unwrap();
                let slot = self.doc.nodes[id].components.iter().position(|c| c == "ColliderComponent").unwrap();
                self.request(json!({"op":"property","id":id,"ids":[id,parent],
                    "index":slot,"name":"Trigger","value":"True"}));
                stage = 288;
            }
            (288..=291, "nodeUpdated") if !self.session.busy => {
                let ids = self.doc.ids();
                assert_eq!(ids.len(), 2);
                assert_eq!(ids[0], id);
                for &index in &ids {
                    let component = self.doc.nodes[index].properties.iter()
                        .find(|c| c.name == "ColliderComponent").unwrap();
                    let trigger = component.fields.iter().find(|f| f.name == "Trigger").unwrap();
                    assert_eq!(trigger.value, if test.stage % 2 == 0 { "True" } else { "False" });
                }
                if test.stage < 291 {
                    self.request(json!({"op":if test.stage == 289 { "redo" } else { "undo" }}));
                } else {
                    let parent = ids[1];
                    self.doc.select(id);
                    self.sync_selection();
                    stage = 11;
                    self.request(json!({"op":"reparent","id":id,"parent":parent}));
                }
            }
            (11, "changed") => {
                assert!(self.doc.nodes[id].parent >= 0);
                self.request(json!({"op":"delete","id":id}));
            }
            (12, "changed") => {
                assert_eq!(count, test.original_count + 1);
                self.request(json!({"op":"undo"}));
            }
            (13, "changed") => {
                assert_eq!(count, test.original_count + 2);
                self.request(json!({"op":"redo"}));
            }
            (14, "changed") => {
                assert_eq!(count, test.original_count + 1);
                self.request(json!({"op":"delete","id":id}));
            }
            (15, "changed") => {
                assert_eq!(count, test.original_count);
                self.save_copy(file, true);
            }
            (16, "saved") => {
                self.load_request(json!({"op":"load","path":file}));
            }
            (17, "loaded") => {
                assert_eq!(count, test.original_count);
                self.request(json!({"op":"view","game":true}));
            }
            (18, "mode") => {
                assert!(self.session.game && !self.session.playing && !self.doc.project_explicit);
                self.request(json!({"op":"play"}));
            }
            (19, "mode") => {
                assert!(self.session.playing && self.session.game);
                self.viewport
                    .post(json!({"op":"key","key":"W","down":true}));
                self.request(json!({"op":"pause"}));
            }
            (20, "mode") => {
                assert!(self.session.paused);
                self.request(json!({"op":"step"}));
            }
            (21, "mode") => {
                assert!(self.session.paused);
                self.request(json!({"op":"keepTransforms","ids":[id],"positionOnly":false}));
                stage = 96;
            }
            (96, "changed" | "nodeUpdated") if !self.session.busy => {
                assert!(self.session.paused);
                self.request(json!({"op":"stop"}));
                stage = 22;
            }
            (22, "mode") => {
                assert!(!self.session.playing && !self.session.game);
                self.load_request(json!({"op":"newProject","path":test.folder.join("StudioCheck")}));
            }
            (23, "loaded") => {
                assert!(
                    self.doc.project_explicit
                        && self.doc.project_file.is_file()
                        && self.doc.path.is_file()
                );
                self.load_request(json!({"op":"new"}));
            }
            (24, "loaded") => {
                assert!(self.doc.path.as_os_str().is_empty());
                self.set_detail_filter("其他组件".into());
                self.request(json!({"op":"skySettings"}));
                stage = 200;
            }
            (200, "changed") => {
                assert!(self.session.detail_filter.is_empty() && self.doc.group.is_empty());
                let node = &self.doc.nodes[id];
                let index = node.components.iter().position(|c| c == "EnvironmentComponent").unwrap();
                let fields = &node.properties[index].fields;
                assert!(fields.iter().any(|p| p.kind == "panorama" && p.primary_light && p.value == ""));
                assert!(fields.iter().any(|p| p.name == "SkyBrightness" && p.range.is_some()));
                let hdr = test.folder.join("sky.hdr");
                std::fs::write(&hdr, b"#?RGBE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 2\n\x56\x77\xc0\x81\xaa\xbb\xff\x81").unwrap();
                self.import_sky(id, index, &[hdr], false);
            }
            (201, "nodeUpdated") if !self.session.busy => {
                let fields = &self.doc.nodes[id].properties;
                assert!(fields.iter().flat_map(|c| &c.fields).any(|p|
                    p.kind == "panorama" && p.primary_light && p.value == "sky.hdr"));
                self.request(json!({"op":"undo"}));
            }
            (202, "changed") => {
                let fields = &self.doc.nodes[id].properties;
                assert!(fields.iter().flat_map(|c| &c.fields).any(|p| p.kind == "panorama" && p.value == ""));
                self.load_request(json!({"op":"new"}));
            }
            (203, "loaded") => {
                let camera = self.doc.nodes.iter().position(|n| n.components.iter().any(|c| c == "CameraComponent")).unwrap();
                self.select(camera);
                stage = 170;
            }
            (170, "auxReady") if self.session.views.ready == 8 => {
                assert!(self.session.views.info.camera.is_some());
                self.edit_view(views::Command::Dismiss);
                assert!(self.session.views.dismissed);
                stage = 204;
            }
            (204, "auxReady") if self.session.views.ready == 0 => {
                assert!(self.session.views.dismissed && self.session.views.info.preview);
                self.toggle_plane_view();
                self.select(id);
                assert!(!self.session.views.dismissed);
            }
            (205, "auxReady") if self.session.views.ready == 8 => {
                assert!(self.session.before_2d.is_some() && self.session.views.info.camera.is_some());
                assert_eq!(self.session.views.info.names[0], "前视");
                self.edit_view(views::Command::Pin);
                self.toggle_plane_view();
                self.edit_view(views::Command::Set(7));
                stage = 171;
            }
            (171, "viewState") if self.session.views.info.pinned && self.session.views.info.marks & 128 != 0 => {
                let other = self.doc.nodes.iter().position(|n| !n.components.iter().any(|c| c == "CameraComponent")).unwrap();
                self.select(other);
                self.edit_view(views::Command::Quad);
            }
            (172, "auxReady") if self.session.views.ready == 3 => {
                assert!(self.session.views.info.pinned);
                assert_eq!(self.session.views.info.names[1], "顶视");
                self.edit_view(views::Command::Swap(0));
            }
            (173, "viewState") if self.session.views.info.names[0] == "顶视" => {
                assert!(self.session.ortho);
                self.edit_view(views::Command::Go(7));
                self.edit_view(views::Command::Quad);
            }
            (174, "auxReady") if self.session.views.ready == 8 => {
                assert!(!self.session.ortho && !self.doc.dirty);
                self.edit_view(views::Command::Pin);
                self.edit_view(views::Command::Clear(7));
            }
            (175, "viewState") if !self.session.views.info.pinned && self.session.views.info.marks == 0 => {
                self.view_tool(view_tools::Command::Fov(75));
                stage = 220;
            }
            (220, "viewState") if (self.session.views.info.fov - 75.).abs() < 0.01 => {
                self.view_tool(view_tools::Command::Direction("top"));
            }
            (221..=226, "viewState") => {
                let names = ["顶视", "底视", "前视", "后视", "左视", "右视"];
                let next = ["bottom", "front", "back", "left", "right", "perspective"];
                let index = test.stage - 221;
                assert!(self.session.ortho);
                assert_eq!(self.session.views.info.names[0], names[index]);
                self.view_tool(view_tools::Command::Direction(next[index]));
            }
            (227, "viewState") if !self.session.ortho => {
                let camera = self.doc.nodes.iter().position(|n| n.components.iter().any(|c| c == "CameraComponent")).unwrap();
                self.view_tool(view_tools::Command::Camera(camera));
            }
            (228, "viewState") if self.session.views.info.can_restore => {
                self.view_tool(view_tools::Command::Back);
            }
            (229, "viewState") if !self.session.views.info.can_restore => {
                assert!(!self.doc.dirty && !self.session.ortho);
                assert!((self.session.views.info.fov - 75.).abs() < 0.01);
                self.view_tool(view_tools::Command::Shading(view_tools::Mode::WorldNormal));
                self.view_tool(view_tools::Command::Grid(1));
                self.view_tool(view_tools::Command::Toggle(view_tools::Flag::Clean));
            }
            (230, "stats") => {
                self.view_tool(view_tools::Command::ClearGuides);
                self.view_tool(view_tools::Command::ResetDisplay);
                self.view_tool(view_tools::Command::Shading(view_tools::Mode::Lit));
                self.view_tool(view_tools::Command::Fov(60));
            }
            (231, "viewState") if (self.session.views.info.fov - 60.).abs() < 0.01 => {
                assert!(!self.doc.dirty);
                self.activate_world(world::Mode::Terrain);
                stage = 140;
            }
            (140, "worldState") if self.session.world.snapshot.mode == "terrain" => {
                assert!(self.session.world.snapshot.roots.is_empty());
                self.check_world_click(0.);
            }
            (141, "changed") => {
                assert!(self.doc.undo && self.doc.dirty);
                assert_eq!(self.session.world.snapshot.roots.len(), 1);
                self.activate_world(world::Mode::Foliage);
            }
            (142, "worldState") if self.session.world.snapshot.mode == "foliage" => {
                self.check_world_click(0.);
            }
            (143, "changed") => {
                assert!(self.session.world.snapshot.plants > 0);
                self.activate_world(world::Mode::Spline);
            }
            (144, "worldState") if self.session.world.snapshot.mode == "spline" => {
                self.check_world_click(-40.);
                self.check_world_click(40.);
                self.world_phase("finish", None);
            }
            (145, "changed") => {
                assert_eq!(self.session.world.snapshot.lines, 1);
                assert_eq!(self.session.world.snapshot.line_items.len(), 1);
                self.world_phase("editLine", Some(0));
                stage = 150;
            }
            (150, "worldState") if self.session.world.snapshot.editing() == Some(0) => {
                assert_eq!(self.session.world.snapshot.points, 2);
                assert_eq!(self.session.world.brush(world::Mode::Spline).0, "road");
                self.check_world_click(80.);
                self.world_phase("finish", None);
            }
            (151, "changed") => {
                assert_eq!(self.session.world.snapshot.lines, 1);
                assert!(self.session.world.snapshot.editing().is_none());
                self.world_phase("editLine", Some(0));
            }
            (152, "worldState") if self.session.world.snapshot.editing() == Some(0) => {
                assert_eq!(self.session.world.snapshot.points, 3);
                self.world_phase("cancel", None);
            }
            (153, "worldState") if !self.session.world.draft() => {
                self.world_phase("deleteLine", Some(0));
            }
            (154, "changed") => {
                assert_eq!(self.session.world.snapshot.lines, 0);
                self.request(json!({"op":"undo"}));
            }
            (155, "changed") => {
                assert_eq!(self.session.world.snapshot.lines, 1);
                self.activate_world(world::Mode::Blocks);
                stage = 146;
            }
            (146, "worldState") if self.session.world.snapshot.mode == "blocks" => {
                self.check_world_click(0.);
            }
            (147, "changed") => {
                assert_eq!(self.session.world.snapshot.blocks, 1);
                self.request(json!({"op":"undo"}));
            }
            (148, "changed") => {
                assert!(self.doc.redo);
                assert_eq!(self.session.world.snapshot.blocks, 0);
                assert_eq!(self.session.world.snapshot.lines, 1);
                self.exit_world();
                self.load_request(json!({"op":"new"}));
            }
            (149, "loaded") => {
                assert!(self.session.world.mode.is_none() && !self.doc.undo);
                self.session.tool = Tool::Move;
                self.set_tool();
                self.request(json!({"op":"create","shape":"button"}));
                stage = 120;
            }
            (120, "changed") => {
                let button = &self.doc.nodes[id];
                assert!(button.can_edit_anchors && button.name == "Button");
                assert_eq!(self.doc.nodes[button.parent as usize].name, "Canvas");
                assert_eq!(
                    self.doc
                        .nodes
                        .iter()
                        .filter(|n| n.name == "EventSystem")
                        .count(),
                    1
                );
                stage = 125;
            }
            (125, "stats") if self.session.ui_rect.is_some() => {
                let [x, y, ..] = self.session.handles[0];
                let drag = self
                    .session
                    .ui_rect
                    .unwrap()
                    .hit(id, x, y, 1., handles::Hit::Center)
                    .unwrap();
                let [ax, ay, az] = drag.position(25., -10., 0.).unwrap();
                assert!(drag.anchored && ax > 0. && ay > 0. && az == 0.);
                self.session.anchor_picker = true;
                stage = 121;
                cx.notify();
            }
            (122, "changed" | "nodeUpdated") => {
                let rect = &self.doc.nodes[id].properties[0];
                for key in ["AnchorMin.X", "AnchorMin.Y", "AnchorMax.X", "AnchorMax.Y"] {
                    assert!(rect.fields.iter().any(|f| f.name == key && f.value == "1"));
                }
                self.request(json!({"op":"undo"}));
            }
            (123, "changed") => {
                assert_eq!(self.doc.nodes[id].name, "Button");
                self.request(json!({"op":"undo"}));
            }
            (124, "changed") => {
                assert_eq!(count, 2);
                self.request(json!({"op":"create","shape":"cube"}));
                stage = 25;
            }
            (25, "changed") => {
                self.viewport.post(json!({"op":"focus"}));
                self.session.tool = Tool::Rotate;
                self.set_tool();
            }
            (26, "stats") if self.session.handles.len() > 8 => {
                let [x, y, _, _, _] = self.session.handles[0];
                let hit = handles::pick(&self.session.handles, Tool::Rotate, None, x, y);
                assert!(matches!(hit, handles::Hit::Axis(..)));
                self.session.tool = Tool::Scale;
                self.set_tool();
            }
            (27, "stats") if (1..=3).contains(&self.session.handles.len()) => {
                let [_, _, x, y, _] = self.session.handles[0];
                let hit = handles::pick(&self.session.handles, Tool::Scale, None, x, y);
                assert!(matches!(hit, handles::Hit::Axis(..)));
                self.session.tool = Tool::Move;
                self.set_tool();
            }
            (28, "stats") if !self.session.handles.is_empty() => {
                let root = self.doc.project_root.join("Assets");
                assert_eq!(
                    root.canonicalize().unwrap(),
                    test.folder
                        .join("StudioCheck/Assets")
                        .canonicalize()
                        .unwrap()
                );
                self.begin_asset(project::NewAsset::Folder);
                assert!(self.editing(Field::NewAsset(project::NewAsset::Folder)));
                self.create_asset(project::NewAsset::Folder, "功能测试".into());
                stage = 50;
            }
            (50, "changed") => {
                let selected = self.session.selected_asset.unwrap();
                let folder = self.session.assets.files[selected].path.clone();
                assert!(folder.is_dir() && folder.ends_with("功能测试"));
                #[cfg(any(debug_assertions, feature = "test-probes"))]
                {
                    asset_drag::start(self, folder);
                    stage = 240;
                }
                #[cfg(not(any(debug_assertions, feature = "test-probes")))]
                {
                    self.session.assets.go(folder);
                    self.check_create_material();
                    stage = 110;
                }
            }
            #[cfg(any(debug_assertions, feature = "test-probes"))]
            (240 | 243..=246 | 249 | 251..=253, "changed" | "nodeUpdated") if !self.session.busy => {
                asset_drag::verify(self, test.stage);
            }
            #[cfg(any(debug_assertions, feature = "test-probes"))]
            (254, "changed") => {
                assert!(!self.doc.nodes[id].components.iter().any(|c| c == "DecalProjectorComponent"));
                self.set_detail_filter(String::new());
                self.check_create_material();
                stage = 110;
            }
            (110, "changed") => {
                let material = self.selected_file().unwrap().path.clone();
                assert!(material.ends_with("功能测试/陶瓷.cgmat"));
                self.session.assets.parent_material = Some(material);
                let instance = project::NewAsset::Resource(".cgmi");
                self.begin_asset(instance);
                self.create_asset(instance, "陶瓷_实例".into());
            }
            (111, "changed") => {
                let path = &self.selected_file().unwrap().path;
                assert!(path.ends_with("功能测试/陶瓷_实例.cgmi"));
                let read =
                    |path| serde_json::from_slice::<Value>(&std::fs::read(path).unwrap()).unwrap();
                let parent = read(path.with_file_name("陶瓷.cgmat.meta"));
                assert!(parent["Guid"].as_str().is_some_and(|guid| !guid.is_empty()));
                assert_eq!(read(path.clone())["Data"]["ParentId"], parent["Guid"]);
                self.create_asset(project::NewAsset::ScriptAttach, "StudioProbe".into());
                stage = 40;
            }
            (40, "changed") => {
                assert!(
                    self.doc.nodes[id]
                        .components
                        .iter()
                        .any(|s| s.contains("Script"))
                );
                let script = self.session.assets.folder.join("StudioProbe.cs");
                assert!(script.is_file());
                // Give the inspector its own fixture, then reattach to read the edited source.
                std::fs::write(script, r#"using CuiGuang;
                    using System.Numerics;
                    public class StudioProbe : Behaviour
                    {
                        [CuiGuang.Header("旋转设置"), CuiGuang.Tooltip("每秒旋转角度"), CuiGuang.Range(-180f, 180f)]
                        [Serialize] private float speed = 30f;
                        [Serialize] private Vector3 axis = new(0f, 1f, 0f);
                        void Awake()
                        {
                            var root = new CuiGuang.Core.GameObject("PersistentProbe") { Persistent = true };
                            root.Add(new CuiGuang.Core.RotateComponent());
                            scene.AddObject(root);
                        }
                    }"#).unwrap();
                self.request(json!({"op":"undo"}));
                stage = 112;
            }
            (112, "changed") => {
                assert!(self.doc.redo);
                self.request(json!({"op":"redo"}));
            }
            (113, "changed") => {
                let index = self.doc.nodes[id].properties.len() - 1;
                let info = &self.doc.nodes[id].properties[index];
                assert!(
                    info.fields
                        .iter()
                        .any(|f| f.name == "speed" && f.value == "30")
                );
                assert!(
                    info.fields
                        .iter()
                        .any(|f| f.name == "axis.Y" && f.value == "1")
                );
                let speed = info.fields.iter().find(|f| f.name == "speed").unwrap();
                assert!(speed.range.is_some() && speed.header.is_some() && speed.tooltip.is_some());
                stage = 70;
            }
            (71, "changed" | "nodeUpdated") => {
                let info = self.doc.nodes[id].properties.last().unwrap();
                assert!(
                    info.fields
                        .iter()
                        .any(|f| f.name == "speed" && f.value == "-180")
                );
                self.request(json!({"op":"undo"}));
            }
            (72, "changed") => {
                let index = self.doc.nodes[id].properties.len() - 1;
                let info = &self.doc.nodes[id].properties[index];
                assert!(
                    info.fields
                        .iter()
                        .any(|f| f.name == "speed" && f.value == "30")
                );
                self.request(
                    json!({"op":"property","id":id,"index":index,"name":"speed","value":"2.75"}),
                );
                stage = 43;
            }
            (43, "changed" | "nodeUpdated") => {
                let info = self.doc.nodes[id].properties.last().unwrap();
                assert!(
                    info.fields
                        .iter()
                        .any(|f| f.name == "speed" && f.value == "2.75")
                );
                self.start_play();
                stage = 187;
            }
            (187, "mode") => {
                assert_eq!(self.doc.scene_divider(), Some(1));
                let root = self.doc.rows()[0].0;
                assert_eq!(self.doc.nodes[root].name, "PersistentProbe");
                self.select(root);
            }
            (188, "nodeUpdated") => {
                assert!(self.doc.runtime_only_selection());
                assert_eq!(self.doc.nodes[id].properties[0].name, "RotateComponent");
                self.request(json!({"op":"persistent","id":id,"value":false}));
                stage = 190;
            }
            (190, "playHierarchy") => {
                assert!(self.doc.scene_divider().is_none());
                assert_eq!(self.doc.nodes[id].name, "PersistentProbe");
                self.request(json!({"op":"stop"}));
                stage = 189;
            }
            (189, "mode") => {
                assert!(self.doc.scene_divider().is_none());
                assert!(self.doc.nodes.iter().all(|n| n.name != "PersistentProbe"));
                assert!(self.doc.nodes[id].properties.iter().any(|c| c.name == "StudioProbe"));
                self.create_asset(project::NewAsset::Prefab, "旋转方块".into());
                stage = 51;
            }
            (51, "changed") => {
                let selected = self.session.selected_asset.unwrap();
                let prefab = self.session.assets.files[selected].path.clone();
                assert!(prefab.is_file() && prefab.ends_with("旋转方块.prefab"));
                assert!(self.doc.nodes[id].prefab.is_some());
                assert!(self.apply_asset(&prefab));
            }
            (52, "changed") => {
                assert_eq!(count, 4);
                let script = self.doc.nodes[id]
                    .properties
                    .iter()
                    .find(|info| info.name == "StudioProbe")
                    .unwrap();
                assert!(
                    script
                        .fields
                        .iter()
                        .any(|field| field.name == "speed" && field.value == "2.75")
                );
                self.create_asset(project::NewAsset::Script, "ExtraProbe.cs".into());
            }
            (53, "changed") => {
                let selected = self.session.selected_asset.unwrap();
                let script = self.session.assets.files[selected].path.clone();
                assert!(script.is_file() && script.ends_with("ExtraProbe.cs"));
                std::fs::write(script, r#"using CuiGuang;
                    [AddComponentMenu("示例/控制器",10), RequireComponent(typeof(RigidBodyComponent)),DisallowMultipleComponent]
                    public class ExtraProbe: Behaviour {public CheckConfig item;}
                    [AssetMenu(MenuName="测试/配置", FileName="测试配置")]
                    public class CheckConfig : DataAsset {public int score=3;}"#).unwrap();
                self.open_component_picker();
                stage = 85;
            }
            (85, "componentMenu") => {
                assert!(self.editing(Field::Component));
                // Wait for the popup to paint and check_picker to dismiss and reopen it.
                stage = 86;
            }
            (87, "componentMenu") => {
                assert!(self.editing(Field::Component));
                self.session.picker.filter("示例 控制器");
                self.pick_component(None);
                stage = 54;
            }
            (54, "changed") => {
                assert!(
                    self.doc.nodes[id]
                        .components
                        .iter()
                        .any(|c| c == "RigidBodyComponent")
                );
                assert!(
                    self.doc.nodes[id]
                        .properties
                        .iter()
                        .any(|info| info.name == "ExtraProbe")
                );
                self.request(json!({"op":"assetMenu"}));
                stage = 100;
            }
            (100, "assetMenu") => {
                assert!(self.editing(Field::NewAsset(project::NewAsset::Config)));
                assert_eq!(self.session.assets.configs[0].file, "测试配置");
                self.create_asset(project::NewAsset::Config, "测试配置".into());
            }
            (101, "changed") => {
                let config = "Assets/功能测试/测试配置.asset";
                assert!(self.doc.project_root.join(config).is_file());
                let index = self.doc.nodes[id]
                    .properties
                    .iter()
                    .position(|p| p.name == "ExtraProbe")
                    .unwrap();
                self.request(json!({"op":"property","index":index,"name":"item","value":config}));
            }
            (102, "changed" | "nodeUpdated") => {
                let probe = self.doc.nodes[id]
                    .properties
                    .iter()
                    .find(|p| p.name == "ExtraProbe")
                    .unwrap();
                assert!(probe.fields.iter().any(|f| {
                    f.name == "item" && f.value == "Assets/功能测试/测试配置.asset"
                }));
                self.request(json!({"op":"addComponent","id":id,"type":"Button"}));
            }
            (103, "changed") => {
                self.begin_asset(project::NewAsset::Bindings);
                self.create_asset(project::NewAsset::Bindings, "CheckView".into());
            }
            (104, "changed") => {
                let script = self
                    .doc
                    .project_root
                    .join("Assets/Auto/AutoScript/CheckView.cs");
                assert!(script.is_file());
                assert_eq!(
                    self.session.assets.folder.as_path(),
                    script.parent().unwrap()
                );
                let view = self.doc.nodes[id]
                    .properties
                    .iter()
                    .find(|c| c.name == "CheckView")
                    .unwrap();
                assert!(view.fields.iter().any(
                    |f| f.name.ends_with("_Button") && f.value.as_str().unwrap().contains('#')
                ));
                self.session.assets.go(self.doc.project_root.join("Assets/功能测试"));
                self.begin_asset(project::NewAsset::UiPrefab);
                assert!(self.editing(Field::NewAsset(project::NewAsset::UiPrefab)));
                self.create_asset(project::NewAsset::UiPrefab, "CheckPanel".into());
            }
            (105, "changed") => {
                let assets = self.doc.project_root.join("Assets");
                let selected = self.session.selected_asset.unwrap();
                let prefab = &self.session.assets.files[selected].path;
                assert_eq!(prefab, &assets.join("功能测试/CheckPanel.prefab"));
                assert!(prefab.is_file());
                assert!(assets.join("Auto/AutoScript/UI/CheckPanel.g.cs").is_file());
                assert!(assets.join("Scripts/UI/CheckPanel.Fun.cs").is_file());
                let error = self.doc.project_root.join("Assets/BadProbe.cs");
                std::fs::write(
                    error,
                    "using CuiGuang;\npublic class BadProbe : UnknownBase {}",
                )
                .unwrap();
                self.request(json!({"op":"diagnose"}));
                stage = 90;
            }
            (90, "diagnostics") => {
                let (path, line) = self.session.logs.last().unwrap().location.clone().unwrap();
                assert_eq!(line, 2);
                assert!(path.ends_with("BadProbe.cs"));
                self.show_source(path.clone(), line);
                assert!(self.session.source.as_ref().unwrap().lines[1].contains("UnknownBase"));
                std::fs::remove_file(path).unwrap();
                self.log("修复测试脚本");
                self.request(json!({"op":"diagnose"}));
            }
            (91, "diagnostics") => {
                self.session.logs.retain(|l| l.location.is_none());
                self.display_bottom(false);
                self.request(json!({"op":"applyPrefab","id":id,"confirmed":true}));
            }
            (92, "changed") => {
                self.request(json!({"op":"revertPrefab","id":id}));
            }
            (93, "changed") => {
                let other = self
                    .doc
                    .nodes
                    .iter()
                    .position(|n| n.prefab.is_some() && !std::ptr::eq(n, &self.doc.nodes[id]))
                    .unwrap();
                self.choose_nodes(other, true, false);
                self.request(json!({"op":"enabled","ids":self.doc.ids(),"value":false}));
            }
            (94, "changed" | "nodeUpdated") => {
                assert_eq!(self.doc.group.len(), 2);
                assert!(
                    self.doc
                        .group
                        .iter()
                        .all(|&i| !self.doc.nodes[i].state.enabled)
                );
                self.request(json!({"op":"undo"}));
            }
            (95, "nodeUpdated") if !self.session.busy => {
                assert_eq!(self.doc.group.len(), 2);
                assert!(self.doc.group.iter().all(|&i| self.doc.nodes[i].state.enabled));
                stage = 41;
                let root = self.doc.project_root.join("Assets");
                let prefab = "07 方块预制体.prefab";
                let material = "01 棋盘格.cgmat";
                let effect = "06 粒子发射器.cgfx";
                if let Some(source) = project::sample_path("AssetStudio/Assets")
                    && source.join(prefab).is_file()
                    && source.join(material).is_file()
                    && source.join(effect).is_file()
                {
                    for name in [prefab, material, effect] {
                        std::fs::copy(source.join(name), root.join(name)).unwrap();
                        let meta = format!("{name}.meta");
                        if source.join(&meta).is_file() {
                            std::fs::copy(source.join(&meta), root.join(&meta)).unwrap();
                        }
                    }
                    assert!(self.apply_asset(&root.join(material)));
                } else {
                    self.load_request(json!({"op":"load","path":test.original_path}));
                    stage = 29;
                }
            }
            (41, "changed") => {
                let prefab = self.doc.project_root.join("Assets/07 方块预制体.prefab");
                let center = self.viewport.bounds.get().center();
                self.place_asset(&prefab, center, false, false);
                assert!(self.session.placing_asset);
                self.cancel_placement();
                self.place_asset(&prefab, center, true, true);
                assert!(!self.session.placing_asset && self.session.busy);
            }
            (42, "changed") => {
                assert!(count > 3);
                assert!(self.apply_asset(&self.doc.project_root.join("Assets/06 粒子发射器.cgfx")));
                stage = 130;
            }
            (130, "changed") => {
                assert!(
                    self.doc.nodes[id]
                        .components
                        .iter()
                        .any(|c| c == "ParticlesComponent")
                );
                // Touch only the disposable copy created by stage 95. Wait for
                // a real filesystem notification, then the background patch.
                let effect = self.doc.project_root.join("Assets/06 粒子发射器.cgfx");
                std::fs::write(&effect, std::fs::read(&effect).unwrap()).unwrap();
                stage = 131;
            }
            (131, "nodeUpdated") => {
                assert!(self.status.starts_with("已同步"));
                self.request(json!({"op":"undo"}));
                stage = 132;
            }
            (132, "changed") => {
                assert!(self.doc.redo && self.doc.nodes[id].components.iter().any(|c| c == "ParticlesComponent"));
                test.tested_assets = true;
                self.load_request(json!({"op":"load","path":test.original_path}));
                stage = 29;
            }
            (29, "loaded") => {
                assert_eq!(count, test.original_count);
                self.request(json!({"op":"scenePerformance"}));
                stage = 270;
            }
            (270, "scenePerformance") => {
                let inspection = self.session.perf.inspection.take().unwrap();
                assert!(!inspection.summary.is_empty());
                for item in inspection.findings {
                    assert_eq!(self.doc.nodes[item.id].view_key, item.key);
                }
                self.session.profiling=true;
                self.viewport.post(json!({"op":"profile","value":true}));
                self.request_diagnostics("textures",0,None);
                stage=271;
            }
            (271,"runtimeDiagnostics")=>{
                let page=self.session.perf.diagnostics.take().unwrap();
                assert_eq!(page.section,"textures");
                assert!(page.pages>0 && !page.summary.is_empty());
                self.request_diagnostics("navigation",0,None);
                stage=272;
            }
            (272,"runtimeDiagnostics")=>{
                let page=self.session.perf.diagnostics.take().unwrap();
                assert_eq!(page.section,"navigation");
                assert!(page.pages>0 && !page.summary.is_empty());
                self.live = true;
                self.viewport.post(json!({"op":"live","value":true}));
                if !test.editor {
                    self.session.profiling = false;
                    self.viewport.post(json!({"op":"profile","value":false}));
                }
                stage = 30;
            }
            (30, "stats") if self.fps > 0 => {
                if test.editor {
                    // Wait for the first frame at both sizes before inspecting
                    // the native control cutouts and the re-docked viewport.
                    if self.viewport.toolbar_visible() {
                        self.session.layout.tree_left = true;
                        self.session.layout.full_drawer = true;
                        self.session.layout.toolbar_docked = true;
                        stage = 140;
                        cx.notify();
                    } else {
                        stage = 30;
                    }
                }
                std::fs::write(test.folder.join("warmup.txt"), &self.stats).unwrap();
            }
            (140, "stats") if self.viewport.bounds.get().origin.x >= px(190.)
                && !self.viewport.toolbar_visible() => {
                self.session.layout = layout::Layout::default();
                self.inspector.scroll_to_bottom();
                stage = 31;
                cx.notify();
            }
            (31, "stats") if self.fps > 0 && (!test.editor || self.viewport.toolbar_visible()) => {
                let mut report = format!(
                    "{}   {} nodes   {}   {}   peak tree range {}{}",
                    self.doc.name,
                    count,
                    self.doc.device,
                    self.stats,
                    test.peak_rows,
                    if test.editor {
                        "\nCreate, rename, filter, component, field, duplicate, reparent, delete, undo, redo, save, game, play, pause, step, stop, project, blank scene, GPU handles passed."
                    } else {
                        ""
                    }
                );
                if test.editor {
                    assert!(
                        self.session
                            .profile
                            .as_ref()
                            .is_some_and(|p| !p.samples.is_empty() && p.p95 > 0.0)
                    );
                    let profile = self.session.profile.as_ref().unwrap();
                    assert_eq!(profile.samples.len(), profile.timeline.len());
                    assert!(profile.timeline.windows(2).all(|p| p[0].id < p[1].id));
                    assert!(profile.memory.is_some() && profile.configuration.is_some());
                    let render=profile.write_render_frames().unwrap();
                    let rows=std::fs::read_to_string(&render).unwrap();
                    assert_eq!(rows.lines().count(),profile.timeline.len()+1);
                    assert!(rows.lines().all(|l|l.split(',').count()==10));
                    assert!(profile.timeline.iter().any(|f| f.render_stats.as_ref()
                        .and_then(|r|r.detail.scene_sync_ms).is_some_and(|ms|ms>0.)));
                    std::fs::write(test.folder.join("render.csv"),rows).unwrap();
                    std::fs::remove_file(render).unwrap();
                    let detailed = profile.write_frames(true).unwrap();
                    let capture = std::fs::read_to_string(&detailed).unwrap();
                    assert_eq!(capture.lines().count(), profile.timeline.len() + 1);
                    assert!(capture.lines().all(|l| l.split(',').count() == 47));
                    std::fs::write(test.folder.join("details.csv"), capture).unwrap();
                    std::fs::remove_file(detailed).unwrap();
                    let csv = profile.save_frames().unwrap();
                    let capture = std::fs::read_to_string(&csv).unwrap();
                    assert_eq!(capture.lines().count(), profile.timeline.len() + 1);
                    assert!(capture.lines().all(|l| l.split(',').count() == 16));
                    std::fs::write(test.folder.join("frames.csv"), capture).unwrap();
                    std::fs::remove_file(csv).unwrap();
                    report.push_str("\nFrame numbers, CPU breakdown and per-frame CSV export passed.");
                    report.push_str("\nScene performance inspection, memory snapshot and 47-column CSV passed.");
                    report.push_str("\nPlay-mode input release, component edit, visibility, paused transform, activation and stop restore passed.");
                    report.push_str("\nPersistent scene grouping, runtime inspector and document restoration passed.");
                    report.push_str("\nViewport toolbar, split outliner, full-width drawer and default layout restore passed.");
                    report.push_str("\nCamera preview, dismiss and reselect in 2D, pin, 3 orthographic companion surfaces, view swap and bookmark restore passed.");
                    report.push_str("\nSix orthographic directions, perspective, FOV, camera view and return, shading and display commands passed.");
                    report.push_str("\nSky settings, primary light selection, HDR panorama import and undo passed.");
                    report.push_str("\nWorld viewport sculpt, foliage, spline creation, re-edit, cancel, delete, block placement, undo and mode exit passed.");
                    report.push_str("\nF6 compilation diagnostics, source line, prefab apply/revert, batch activation, keep transforms, DataAsset asset creation, UI bindings and F8 frame history passed.");
                    report.push_str("\nCanvas, EventSystem, projected UI handles, button, anchor preset click and composite undo passed.");
                    #[cfg(any(debug_assertions, feature = "test-probes"))]
                    report.push_str("\nAudio clip selection, project-to-inspector drag, exact normal map targeting, clear and undo passed.");
                    report.push_str("\nNew folder, material and linked instance, C# template, component popup dismissal and search, RequireComponent, slider drag and undo, field editing, prefab creation and reuse passed.");
                    if self.inspector.max_offset().y > px(1.) {
                        assert!(self.inspector.offset().y < px(0.));
                        report.push_str(&format!(
                            " Inspector scrolled {:.0} px.",
                            -f32::from(self.inspector.offset().y)
                        ));
                    }
                    if test.tested_assets {
                        report.push_str(" Material, prefab preview/cancel/drop, particle file notification, linked update and undo passed.");
                    }
                }
                std::fs::write(test.folder.join("passed.txt"), report).unwrap();
                cx.quit();
                return;
            }
            _ => stage = test.stage,
        }
        if stage != test.stage {
            use std::io::Write;
            let elapsed = test.since.elapsed().as_secs_f64() * 1000.;
            if let Ok(mut log) = std::fs::OpenOptions::new()
                .append(true).create(true).open(test.folder.join("stages.csv"))
            {
                if test.stage == 0 {
                    let _ = writeln!(log, "stage,message,elapsed_ms,next_stage");
                }
                let _ = writeln!(log, "{},{kind},{elapsed:.3},{stage}", test.stage);
            }
            test.since = std::time::Instant::now();
        }
        test.stage = stage;
        self.check = Some(test);
    }
}
