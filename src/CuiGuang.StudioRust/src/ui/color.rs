use super::*;
use std::io::{self, BufRead, BufReader};
use std::process::Stdio;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::EnableWindow;

fn normalized(text: &str, mode: &str) -> Option<String> {
    let text = text.trim();
    let hex = text.strip_prefix('#').unwrap_or(text);
    if !(matches!(hex.len(), 3 | 6) || mode == "argb" && matches!(hex.len(), 4 | 8))
        || !hex.bytes().all(|b| b.is_ascii_hexdigit())
    {
        return None;
    }
    let mut value = String::from("#");
    for ch in hex.chars().map(|ch| ch.to_ascii_uppercase()) {
        value.push(ch);
        if hex.len() < 6 {
            value.push(ch);
        }
    }
    Some(value)
}

enum Update {
    Preview(String),
    Finished(io::Result<Option<String>>),
}

fn pick(
    owner: isize,
    initial: &str,
    mode: &str,
    events: &async_channel::Sender<Update>,
) -> io::Result<Option<String>> {
    let mut child = viewport::bridge()?
        .args(["--pick-color", &owner.to_string(), initial, mode])
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .spawn()?;
    let mut result = None;
    for line in BufReader::new(child.stdout.take().unwrap())
        .lines()
        .map_while(Result::ok)
    {
        let Ok(response) = serde_json::from_str::<Value>(&line) else {
            continue;
        };
        if let Some(color) = response["preview"]
            .as_str()
            .and_then(|s| normalized(s, mode))
        {
            let _ = events.send_blocking(Update::Preview(color));
        } else if let Some(ok) = response["ok"].as_bool() {
            result = if ok {
                response["color"]
                    .as_str()
                    .and_then(|s| normalized(s, mode))
                    .map(Some)
            } else {
                Some(None)
            };
        }
    }
    if !child.wait()?.success() {
        return Err(io::Error::other("调色盘意外退出。"));
    }
    result.ok_or_else(|| io::Error::other("调色盘未返回有效的颜色。"))
}

// A mesh can have no components at all. For that case the property command
// uses slot -1 and the exact name of the object tint or the slot override.
#[derive(Clone, Copy)]
struct Target(Option<usize>, usize);

impl Target {
    fn field(self, doc: &Document) -> Option<(&document::Property, bool)> {
        let node = doc.nodes.get(doc.id)?;
        if let Some(i) = self.0 {
            let prop = node.properties.get(i)?.fields.get(self.1)?;
            return Some((prop, doc.mixed(i, prop)?));
        }
        let prop = node.mesh_tints.get(self.1)?;
        let mut mixed = false;
        for &id in &doc.group {
            let peer = doc
                .nodes
                .get(id)?
                .mesh_tints
                .iter()
                .find(|p| p.name == prop.name)?;
            mixed |= prop.value != peer.value;
        }
        Some((prop, mixed))
    }

    fn open(self, studio: &mut Studio, window: &mut Window, cx: &mut Context<Studio>) {
        if !studio.inspector_ready() || studio.session.color_dialog {
            return;
        }
        let Some((prop, mixed)) = self.field(&studio.doc) else {
            return;
        };
        let mode = match prop.kind.as_str() {
            "rgb" => "rgb",
            "argb" => "argb",
            _ => return,
        };
        let name = prop.name.clone();
        let value = prop.value.clone();
        let original = normalized(value.as_str().unwrap_or(""), mode);
        let seed = original.clone().unwrap_or_else(|| "#FFFFFF".into());
        let selection = studio.doc.ids();
        let index = self.0.map_or(-1, |i| i as i64);
        let revision = studio.reqs.next;
        let playing = studio.session.playing;
        let owner = &studio.doc.nodes[studio.doc.id];
        let object_name = owner.name.clone();
        let component = self.0.and_then(|i| owner.components.get(i)).cloned();
        let prop_name = name.clone();
        let current = move |s: &Studio| {
            s.inspector_ready()
                && s.reqs.next == revision
                && playing == s.session.playing
                && selection == s.doc.ids()
                && s.doc.nodes.get(s.doc.id).is_some_and(|owner| {
                    owner.name == object_name
                        && self.0.and_then(|i| owner.components.get(i)) == component.as_ref()
                })
                && self.field(&s.doc).is_some_and(|(p, m)| {
                    p.name == prop_name && p.kind == mode && p.value == value && m == mixed
                })
        };
        let owner = viewport::native_id(window) as isize;
        studio.cancel_inspector_input();
        studio.session.color_dialog = true;
        // A modal WPF child can send synchronous Win32 messages to the GPUI
        // owner. Keep pumping messages while it runs, including on cancellation.
        let (send, events) = async_channel::unbounded();
        std::thread::spawn(move || {
            let result = pick(owner, &seed, mode, &send);
            let _ = send.send_blocking(Update::Finished(result));
        });
        cx.spawn_in(window, async move |this, cx| {
            let mut previewing = false;
            let result = loop {
                match events.recv().await {
                    Ok(Update::Preview(color)) => {
                        if !playing && this.update_in(cx, |s, _, _| {
                            if s.doc.group.is_empty() && current(s) {
                                s.viewport.post(json!({"op":"colorPreview","id":s.doc.id,"index":index,"name":name,"value":color}));
                                previewing = true;
                            }
                        }).is_err() { return; }
                    }
                    Ok(Update::Finished(result)) => break result,
                    Err(_) => break Err(io::Error::other("调色盘已断开。")),
                }
            };
            let _ = this.update_in(cx, |s, w, cx| {
                s.session.color_dialog = false;
                if previewing {
                    s.viewport.post(json!({"op":"colorPreview"}));
                }
                cx.notify();
                let color = match result {
                    Ok(Some(color)) => color,
                    Ok(None) => return,
                    Err(error) => {
                        // The worker normally restores its owner in finally.
                        // Recover if the worker crashed while the owner was disabled.
                        if viewport::native_id(w) as isize == owner {
                            unsafe { EnableWindow(viewport::native_id(w), 1); }
                        }
                        s.error(format!("无法打开调色盘，{error}"));
                        return;
                    }
                };
                if !current(s) {
                    s.error("场景或颜色属性已改变，请重新选择颜色。");
                    return;
                }
                if mixed || original.as_ref() != Some(&color) {
                    s.request(json!({"op":"property","id":s.doc.id,"index":index,"name":name,"value":color}));
                }
            });
        }).detach();
        cx.notify();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn inspector_colors_expand_shorthand_and_preserve_leading_alpha() {
        assert_eq!(normalized(" #0cf ", "rgb").as_deref(), Some("#00CCFF"));
        assert_eq!(normalized("09aB", "argb").as_deref(), Some("#0099AABB"));
        assert_eq!(
            normalized("#408090E0", "argb").as_deref(),
            Some("#408090E0")
        );
        assert_eq!(normalized("#FFFFFF", "argb").as_deref(), Some("#FFFFFF"));
        assert_eq!(normalized("#408090E0", "rgb"), None);
        assert_eq!(normalized("GGG", "argb"), None);
        assert_eq!(normalized("0x000000", "argb"), None);
    }

    #[test]
    fn only_matching_material_tints_can_be_edited_together() {
        let node = |name: &str, color: &str| {
            serde_json::from_value(json!({
                "name":"mesh","source":"cube","parent":-1,"meshes":1,"triangles":12,
                "components":[],"values":[0,0,0,0,0,0,1,1,1],"enabled":true,
                "meshTints":[{"name":name,"type":"argb","value":color}]
            }))
            .unwrap()
        };
        let mut doc = Document::default();
        doc.nodes = vec![
            node("Tint", "#FFFFFFFF"),
            node("Tint", "#99000000"),
            node("Tint.0", "#FFFFFFFF"),
        ];
        let mesh = Target(None, 0);
        assert!(!mesh.field(&doc).unwrap().1);
        doc.group.extend([0, 1]);
        assert!(mesh.field(&doc).unwrap().1);
        doc.group.insert(2);
        assert!(mesh.field(&doc).is_none());
        assert!(Target(Some(0), 0).field(&doc).is_none());
    }
}

pub(super) fn swatch(
    component: Option<usize>,
    field: usize,
    prop: &document::Property,
    mixed: bool,
    cx: &mut Context<Studio>,
) -> impl IntoElement + use<> {
    let target = Target(component, field);
    let hex = normalized(prop.value.as_str().unwrap_or(""), &prop.kind)
        .unwrap_or_else(|| "#FFFFFF".into());
    let color = u32::from_str_radix(&hex[1..], 16).unwrap();
    let width = if component.is_some() { 46. } else { 70. };
    let alpha = if hex.len() == 9 {
        (color >> 24) as f32 / 255.
    } else {
        1.
    };
    column()
        .id((
            "choose-color",
            (component.map_or(0, |i| i + 1) << 32) | field,
        ))
        .w(px(width))
        .h(px(18.))
        .flex_none()
        .mr_1()
        .rounded(px(2.))
        .overflow_hidden()
        .border_1()
        .border_color(rgb(HEAD))
        .hover(|b| b.border_color(rgb(BLUE)))
        .bg(rgb(if mixed { HEAD } else { color & 0xffffff }))
        .when(mixed, |b| b.items_center().child(label("—", GOLD)))
        .when(!mixed && prop.kind == "argb", |b| {
            b.justify_end().child(
                div()
                    .h(px(3.))
                    .bg(rgb(BLACK))
                    .child(div().h_full().w(px((width - 2.) * alpha)).bg(rgb(0xffffff))),
            )
        })
        .cursor_pointer()
        .tooltip(|_, cx| cx.new(|_| Hint("单击打开调色盘")).into())
        .on_mouse_down(
            MouseButton::Left,
            cx.listener(move |s, _, w, cx| {
                cx.stop_propagation();
                target.open(s, w, cx);
            }),
        )
}

impl Studio {
    pub(super) fn mesh_tint_rows(&self, cx: &mut Context<Self>) -> Vec<Div> {
        let fields = &self.doc.nodes[self.doc.id].mesh_tints;
        (0..fields.len())
            .filter_map(|j| {
                let target = Target(None, j);
                let (prop, mixed) = target.field(&self.doc)?;
                let text = if mixed {
                    "多个值"
                } else {
                    prop.value.as_str()?
                };
                Some(
                    row()
                        .h(px(24.))
                        .pl(px(18.))
                        .pr(px(7.))
                        .gap_1()
                        .child(
                            label(prop.caption.as_deref().unwrap_or("材质颜色"), TEXT)
                                .flex_1()
                                .truncate(),
                        )
                        .child(swatch(None, j, prop, mixed, cx))
                        .child(
                            label(text, if mixed { GOLD } else { TEXT })
                                .w(px(84.))
                                .cursor_pointer()
                                .on_mouse_down(
                                    MouseButton::Left,
                                    cx.listener(move |s, _, w, cx| target.open(s, w, cx)),
                                ),
                        ),
                )
            })
            .collect()
    }
}
