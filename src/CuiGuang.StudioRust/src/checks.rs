use super::*;

// Exercise normal GPUI hit testing, input dispatch and the document command
// after the control's measured geometry is available. Confined to --check-editor.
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
    pub expected: Option<Transform>,
    pub peak_rows: usize,
    pub editor: bool,
    pub original_count: usize,
    pub original_path: String,
    pub tested_assets: bool,
}

impl Studio {
    // Validate the actual protocol in order. Logs and intermediate frames do
    // not count as acknowledgements of structural edits.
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
            (2, "changed") => {
                assert_eq!(Some(self.doc.nodes[id].state), test.expected);
                assert!(self.doc.redo);
                self.request(json!({"op":"redo"}));
            }
            (3, "changed") => {
                test.expected.as_mut().unwrap().values[0] += 0.75;
                assert_eq!(Some(self.doc.nodes[id].state), test.expected);
                self.save_copy(file, false);
            }
            (4, "saved") => {
                assert!(!self.doc.dirty);
                self.loading = true;
                self.viewport.post(json!({"op":"load","path":file}));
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
                self.request(json!({"op":"rename","id":id,"name":"校验对象 · Rust"}));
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
            (9, "changed") => {
                let fields = &self.doc.nodes[id].properties.last().unwrap().fields;
                assert!(
                    fields
                        .iter()
                        .any(|p| p.name == "Enabled" && p.value == "False")
                );
                self.request(json!({"op":"duplicate","id":id}));
            }
            (10, "changed") => {
                assert_eq!(count, test.original_count + 2);
                let parent = self
                    .doc
                    .nodes
                    .iter()
                    .position(|n| n.name == "校验对象 · Rust")
                    .unwrap();
                self.request(json!({"op":"reparent","id":id,"parent":parent}));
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
                self.loading = true;
                self.viewport.post(json!({"op":"load","path":file}));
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
            (96, "changed") => {
                assert!(self.session.paused);
                self.request(json!({"op":"stop"}));
                stage = 22;
            }
            (22, "mode") => {
                assert!(!self.session.playing && !self.session.game);
                self.viewport
                    .post(json!({"op":"newProject","path":test.folder.join("StudioCheck")}));
            }
            (23, "loaded") => {
                assert!(
                    self.doc.project_explicit
                        && self.doc.project_file.is_file()
                        && self.doc.path.is_file()
                );
                self.viewport.post(json!({"op":"new"}));
            }
            (24, "loaded") => {
                assert!(self.doc.path.as_os_str().is_empty());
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
            (122, "changed") => {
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
                self.session.assets.go(folder);
                let material = project::NewAsset::Resource(".cgmat");
                self.begin_asset(material);
                self.create_asset(material, "陶瓷".into());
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
            (71, "changed") => {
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
            (43, "changed") => {
                let info = self.doc.nodes[id].properties.last().unwrap();
                assert!(
                    info.fields
                        .iter()
                        .any(|f| f.name == "speed" && f.value == "2.75")
                );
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
                std::fs::write(script, r#"using UnityEngine;
                    [AddComponentMenu("示例/控制器",10), RequireComponent(typeof(Rigidbody)),DisallowMultipleComponent]
                    public class ExtraProbe: MonoBehaviour {public CheckConfig item;}
                    [CreateAssetMenu(menuName="测试/配置", fileName="测试配置")]
                    public class CheckConfig : ScriptableObject {public int score=3;}"#).unwrap();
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
            (102, "changed") => {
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
                let view = self.doc.nodes[id]
                    .properties
                    .iter()
                    .find(|c| c.name == "CheckView")
                    .unwrap();
                assert!(view.fields.iter().any(
                    |f| f.name.ends_with("_Button") && f.value.as_str().unwrap().contains('#')
                ));
                let error = self.doc.project_root.join("Assets/BadProbe.cs");
                std::fs::write(
                    error,
                    "using UnityEngine;\npublic class BadProbe : UnknownBase {}",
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
            (94, "changed") => {
                assert_eq!(self.doc.group.len(), 2);
                assert!(
                    self.doc
                        .group
                        .iter()
                        .all(|&i| !self.doc.nodes[i].state.enabled)
                );
                self.request(json!({"op":"undo"}));
            }
            (95, "changed") => {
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
                    self.viewport
                        .post(json!({"op":"load","path":test.original_path}));
                    stage = 29;
                }
            }
            (41, "changed") => {
                assert!(
                    self.apply_asset(&self.doc.project_root.join("Assets/07 方块预制体.prefab"))
                );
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
                test.tested_assets = true;
                self.viewport
                    .post(json!({"op":"load","path":test.original_path}));
                stage = 29;
            }
            (29, "loaded") => {
                assert_eq!(count, test.original_count);
                self.live = true;
                self.viewport.post(json!({"op":"live","value":true}));
                if test.editor {
                    self.session.profiling = true;
                    self.viewport.post(json!({"op":"profile","value":true}));
                }
                stage = 30;
            }
            (30, "stats") if self.fps > 0 => {
                if test.editor {
                    self.inspector.scroll_to_bottom();
                }
                std::fs::write(test.folder.join("warmup.txt"), &self.stats).unwrap();
            }
            (31, "stats") if self.fps > 0 => {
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
                    report.push_str("\nF6 compilation diagnostics, source line, prefab apply/revert, batch activation, keep transforms, ScriptableObject asset creation, UI bindings and F8 frame history passed.");
                    report.push_str("\nCanvas, EventSystem, projected UI handles, button, anchor preset click and composite undo passed.");
                    report.push_str("\nNew folder, material and linked instance, C# template, component popup dismissal and search, RequireComponent, slider drag and undo, field editing, prefab creation and reuse passed.");
                    if self.inspector.max_offset().y > px(1.) {
                        assert!(self.inspector.offset().y < px(0.));
                        report.push_str(&format!(
                            " Inspector scrolled {:.0} px.",
                            -f32::from(self.inspector.offset().y)
                        ));
                    }
                    if test.tested_assets {
                        report.push_str(" Material, prefab and particle effect passed.");
                    }
                }
                std::fs::write(test.folder.join("passed.txt"), report).unwrap();
                cx.quit();
                return;
            }
            _ => stage = test.stage,
        }
        test.stage = stage;
        self.check = Some(test);
    }
}
