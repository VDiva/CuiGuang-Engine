use super::*;
use gpui::{AnyElement, MouseDownEvent, MouseUpEvent, PlatformInput};

const CLIP: &str = "提示音.wav";
const NORMAL: &str = "法线.bmp";

pub(super) fn start(studio: &mut Studio, folder: PathBuf) {
    // Two silent PCM samples. Select and drag within a frame so the test does
    // not need an audio device or a running native preview window.
    let wav = b"RIFF\x28\0\0\0WAVEfmt \x10\0\0\0\x01\0\x01\0\x40\x1f\0\0\
                \x80\x3e\0\0\x02\0\x10\0data\x04\0\0\0\0\0\0\0";
    std::fs::write(folder.join(CLIP), wav).unwrap();
    // A 1 x 1, 24-bit BMP with a flat tangent-space normal and row padding.
    let mut bmp = [0u8; 58];
    bmp[..2].copy_from_slice(b"BM");
    for (offset, value) in [
        (2, 58),
        (10, 54),
        (14, 40),
        (18, 1),
        (22, 1),
        (26, 1),
        (28, 24),
    ] {
        bmp[offset] = value;
    }
    bmp[54..57].copy_from_slice(&[255, 128, 128]);
    std::fs::write(folder.join(NORMAL), bmp).unwrap();
    studio.session.selected_asset = None;
    studio.session.assets.go(folder);
    studio.request(json!({"op":"addComponent","id":studio.doc.id,"type":"AudioSource"}));
}

pub(super) fn verify(studio: &mut Studio, stage: usize) {
    let node = &studio.doc.nodes[studio.doc.id];
    if stage == 245 {
        assert!(!node.components.iter().any(|c| c == "AudioSourceComponent"));
        studio.request(json!({"op":"addComponent","id":studio.doc.id,"type":"DecalProjector"}));
        return;
    }
    let component = node.properties.last().unwrap();
    let field = |name: &str| component.fields.iter().find(|p| p.name == name).unwrap();
    if stage < 245 {
        assert_eq!(field("File").kind, "asset:AudioClip");
        assert_eq!(
            field("File").value,
            if stage == 243 {
                "Assets/功能测试/提示音.wav"
            } else {
                "无"
            }
        );
    } else {
        // The two inputs accept identical types, but only the precise drop
        // target should change. Also verify both sides of undoing Clear.
        assert_eq!(field("Texture").value, "无");
        assert_eq!(
            field("NormalTexture").value,
            if matches!(stage, 249 | 252) {
                "Assets/功能测试/法线.bmp"
            } else {
                "无"
            }
        );
    }
    match stage {
        240 => studio.set_detail_filter("File".into()),
        246 => studio.set_detail_filter("NormalTexture".into()),
        249 => {} // The clear button will be clicked on the next frame.
        _ => studio.request(json!({"op":"undo"})),
    }
}

pub fn asset_source_probe(
    studio: &Studio,
    entry: Option<&project::Entry>,
    cx: &Context<Studio>,
) -> Option<AnyElement> {
    let stage = studio.check.as_ref().filter(|t| t.editor)?.stage;
    let path = &entry?.path;
    ((stage == 241 && path.ends_with(CLIP)) || (stage == 247 && path.ends_with(NORMAL)))
        .then(|| probe(stage, cx.weak_entity()))
}

pub fn asset_target_probe(
    studio: &Studio,
    property: &document::Property,
    cx: &Context<Studio>,
) -> Option<AnyElement> {
    let stage = studio.check.as_ref().filter(|t| t.editor)?.stage;
    ((stage == 242 && property.kind == "asset:AudioClip")
        || (stage == 248 && property.name == "NormalTexture"))
        .then(|| probe(stage, cx.weak_entity()))
}

pub fn asset_clear_probe(
    studio: &Studio,
    property: &document::Property,
    cx: &Context<Studio>,
) -> Option<AnyElement> {
    (studio
        .check
        .as_ref()
        .is_some_and(|t| t.editor && t.stage == 250)
        && property.name == "NormalTexture")
        .then(|| probe(250, cx.weak_entity()))
}

// Measure the source and target on separate frames. Starting the drag must
// bring the component inspector back before we can hit the actual drop zone.
fn probe(stage: usize, owner: gpui::WeakEntity<Studio>) -> AnyElement {
    gpui::canvas(
        |_, _, _| (),
        move |bounds, _, window, _| {
            window.on_next_frame(move |window, cx| {
                let ready = owner.update(cx, |studio, cx| {
                    let Some(test) = studio.check.as_mut().filter(|t| t.stage == stage) else {
                        return false;
                    };
                    test.stage += 1;
                    cx.notify();
                    true
                });
                if !ready.unwrap_or(false) {
                    return;
                }
                let button = MouseButton::Left;
                let position = bounds.center();
                let down = || {
                    PlatformInput::MouseDown(MouseDownEvent {
                        position,
                        button,
                        click_count: 1,
                        ..Default::default()
                    })
                };
                let up = || {
                    PlatformInput::MouseUp(MouseUpEvent {
                        position,
                        button,
                        click_count: 1,
                        ..Default::default()
                    })
                };
                let drag = |position| {
                    PlatformInput::MouseMove(MouseMoveEvent {
                        position,
                        pressed_button: Some(button),
                        ..Default::default()
                    })
                };
                if stage == 241 {
                    window.dispatch_event(down(), cx);
                    owner
                        .read_with(cx, |s, _| assert!(s.selected_media().is_none()))
                        .unwrap();
                    window.dispatch_event(up(), cx);
                    owner
                        .read_with(cx, |s, _| {
                            assert!(s.selected_media().unwrap().path.ends_with(CLIP))
                        })
                        .unwrap();
                }
                if matches!(stage, 241 | 247) {
                    window.dispatch_event(down(), cx);
                    window.dispatch_event(drag(position + gpui::point(px(10.), px(0.))), cx);
                    assert!(cx.has_active_drag());
                    owner
                        .read_with(cx, |s, _| assert!(s.selected_file().is_none()))
                        .unwrap();
                } else {
                    if stage == 250 {
                        window.dispatch_event(down(), cx);
                    } else {
                        assert!(cx.has_active_drag());
                        window.dispatch_event(drag(position), cx);
                    }
                    window.dispatch_event(up(), cx);
                    assert!(!cx.has_active_drag());
                    owner
                        .read_with(cx, |s, _| {
                            assert!(
                                s.session.busy,
                                "asset field was not edited at stage {stage}"
                            )
                        })
                        .unwrap();
                }
            });
        },
    )
    .absolute()
    .inset_0()
    .into_any_element()
}
