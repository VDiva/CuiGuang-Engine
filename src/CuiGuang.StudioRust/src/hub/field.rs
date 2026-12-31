//! A single-line project field. Only the platform IME sees UTF-16 offsets.
//! Internally both ends of a selection are always UTF-8 byte boundaries.
use gpui::{
    App, Bounds, ClipboardItem, ContentMask, Context, CursorStyle, ElementInputHandler,
    EntityInputHandler, FocusHandle, Focusable, KeyDownEvent, MouseButton, MouseDownEvent,
    MouseMoveEvent, MouseUpEvent, Pixels, Point, ShapedLine, SharedString, TextAlign, TextRun,
    UTF16Selection, Window, canvas, div, fill, point, prelude::*, px, rgb, size,
};
use std::ops::Range;

pub(super) struct InputBox {
    focus: FocusHandle,
    value: String,
    hint: SharedString,
    anchor: usize,
    caret: usize,
    marked: Option<Range<usize>>,
    drag: bool,
    offset: Pixels,
    last: Option<(Bounds<Pixels>, ShapedLine)>,
    watching: bool,
}

fn byte_offset(text: &str, unit: usize) -> usize {
    let mut consumed = 0;
    for (i, c) in text.char_indices() {
        consumed += c.len_utf16();
        if consumed > unit {
            return i;
        }
    }
    text.len()
}

#[cfg(test)]
#[test]
fn ime_offsets_keep_path_characters_intact() {
    let value = "D:/场景/🎬";
    for (byte, _) in value.char_indices() {
        assert_eq!(
            byte_offset(value, value[..byte].encode_utf16().count()),
            byte
        );
    }
    let units = value.encode_utf16().count();
    assert_eq!(&value[byte_offset(value, units - 1)..], "🎬");
    assert_eq!(byte_offset(value, units + 10), value.len());
}

impl InputBox {
    pub(super) fn new(value: String, placeholder: &str, cx: &mut Context<Self>) -> Self {
        let caret = value.len();
        Self {
            focus: cx.focus_handle(),
            value,
            hint: placeholder.to_owned().into(),
            caret,
            anchor: caret,
            marked: None,
            drag: false,
            offset: px(0.),
            last: None,
            watching: false,
        }
    }

    pub(super) fn text(&self) -> &str {
        &self.value
    }
    pub(super) fn focused(&self, w: &Window) -> bool {
        self.focus.is_focused(w)
    }
    pub(super) fn composing(&self) -> bool {
        self.marked.is_some()
    }
    pub(super) fn set(&mut self, value: String, cx: &mut Context<Self>) {
        self.value = value;
        self.caret = self.value.len();
        self.anchor = self.caret;
        self.drag = false;
        self.marked = None;
        self.last = None;
        self.offset = px(0.);
        cx.notify();
    }
    pub(super) fn activate(&mut self, select_all: bool, w: &mut Window, cx: &mut Context<Self>) {
        w.focus(&self.focus, cx);
        self.select(
            if select_all { 0 } else { self.value.len() },
            self.value.len(),
            w,
            cx,
        );
    }
    fn selection(&self) -> Range<usize> {
        self.anchor.min(self.caret)..self.anchor.max(self.caret)
    }
    fn bytes(&self, r: Range<usize>) -> Range<usize> {
        byte_offset(&self.value, r.start)..byte_offset(&self.value, r.end.max(r.start))
    }
    fn utf16(&self, r: Range<usize>) -> Range<usize> {
        let start = self.value[..r.start].encode_utf16().count();
        start..start + self.value[r].encode_utf16().count()
    }
    fn select(&mut self, anchor: usize, caret: usize, w: &Window, cx: &mut Context<Self>) {
        self.anchor = anchor;
        self.caret = caret;
        w.notify_text_selection_changed(&self.focus);
        cx.notify();
    }
    fn replace(
        &mut self,
        range: Option<Range<usize>>,
        text: &str,
        marked: bool,
        selection: Option<Range<usize>>,
        w: &Window,
        cx: &mut Context<Self>,
    ) {
        let area = range
            .map(|r| self.bytes(r))
            .or_else(|| self.marked.take())
            .unwrap_or_else(|| self.selection());
        let start = area.start;
        let clean: String = text.chars().filter(|ch| !ch.is_control()).collect();
        let end = start + clean.len();
        self.value.replace_range(area, &clean);
        self.marked = (marked && start < end).then_some(start..end);
        if let Some(sel) = selection {
            self.anchor = start + byte_offset(&clean, sel.start);
            self.caret = start + byte_offset(&clean, sel.end);
        } else {
            self.anchor = end;
            self.caret = end;
        }
        w.notify_text_input_changed(&self.focus);
        cx.notify();
    }
    fn pointer(&self, x: Pixels) -> usize {
        let Some((bounds, line)) = &self.last else {
            return self.caret;
        };
        if self.value.is_empty() {
            return 0;
        }
        if line.text.as_ref() != self.value.as_str() {
            return self.caret;
        }
        line.closest_index_for_x(x - bounds.left() + self.offset)
    }
    fn press(&mut self, e: &MouseDownEvent, w: &mut Window, cx: &mut Context<Self>) {
        cx.stop_propagation();
        w.focus(&self.focus, cx);
        w.request_virtual_keyboard();
        if self.composing() {
            return;
        }
        let index = self.pointer(e.position.x);
        self.drag = e.click_count == 1;
        if e.click_count > 1 {
            self.select(0, self.value.len(), w, cx);
        } else {
            self.select(
                if e.modifiers.shift {
                    self.anchor
                } else {
                    index
                },
                index,
                w,
                cx,
            );
        }
    }
    fn drag_to(&mut self, e: &MouseMoveEvent, w: &mut Window, cx: &mut Context<Self>) {
        if self.drag && e.pressed_button == Some(MouseButton::Left) {
            let index = self.pointer(e.position.x);
            if index != self.caret {
                self.select(self.anchor, index, w, cx);
            }
        }
    }
    fn release(&mut self, _: &MouseUpEvent, _: &mut Window, _: &mut Context<Self>) {
        self.drag = false;
    }

    fn key(&mut self, e: &KeyDownEvent, w: &mut Window, cx: &mut Context<Self>) {
        let stroke = &e.keystroke;
        let key = stroke.key.as_str();
        let ctrl = stroke.modifiers.control;
        let shift = stroke.modifiers.shift;
        if matches!(key, "enter" | "escape" | "tab") || ctrl && matches!(key, "n" | "o" | "f") {
            return;
        }
        // Dead keys and IME preedit are translated by Windows, including the next
        // key after a dead key. Consuming them would suppress TranslateMessage.
        if self.composing() || e.prefer_character_input {
            return;
        }
        cx.stop_propagation();
        let selected = self.selection();
        match (ctrl, key) {
            (true, "a") => self.select(0, self.value.len(), w, cx),
            (true, "c" | "x") if !selected.is_empty() => {
                cx.write_to_clipboard(ClipboardItem::new_string(self.value[selected].to_owned()));
                if key == "x" {
                    self.replace(None, "", false, None, w, cx);
                }
            }
            (true, "v") | (false, "insert") if ctrl || shift => {
                if let Some(s) = cx.read_from_clipboard().and_then(|item| item.text()) {
                    self.replace(None, &s, false, None, w, cx);
                }
            }
            (_, "left" | "right" | "home" | "end" | "backspace" | "delete") => {
                let left = matches!(key, "left" | "backspace");
                let deleting = matches!(key, "backspace" | "delete");
                let next = match key {
                    "home" => 0,
                    "end" => self.value.len(),
                    _ if !selected.is_empty() && !shift => {
                        if left {
                            selected.start
                        } else {
                            selected.end
                        }
                    }
                    _ if left => self.value[..self.caret]
                        .char_indices()
                        .next_back()
                        .map_or(0, |(i, _)| i),
                    _ => {
                        self.caret
                            + self.value[self.caret..]
                                .chars()
                                .next()
                                .map_or(0, char::len_utf8)
                    }
                };
                if deleting {
                    if selected.is_empty() {
                        self.anchor = next;
                    }
                    self.replace(None, "", false, None, w, cx);
                } else {
                    self.select(if shift { self.anchor } else { next }, next, w, cx);
                }
            }
            (false, _) => {
                if let Some(text) = stroke.key_char.as_deref() {
                    self.replace(None, text, false, None, w, cx);
                }
            }
            _ => {}
        }
    }

    fn paint(&mut self, bounds: Bounds<Pixels>, w: &mut Window, cx: &mut Context<Self>) {
        w.handle_input(
            &self.focus,
            ElementInputHandler::new(bounds, cx.entity()),
            cx,
        );
        let placeholder = self.value.is_empty();
        let displayed = if placeholder {
            self.hint.clone()
        } else {
            SharedString::from(self.value.clone())
        };
        let run = TextRun {
            len: displayed.len(),
            font: w.text_style().font(),
            color: rgb(if placeholder { 0x848e9f } else { 0xe5eaf2 }).into(),
            background_color: None,
            underline: None,
            strikethrough: None,
        };
        let line = w.text_system().shape_line(displayed, px(14.), &[run], None);
        let focused = self.focused(w);
        let width = (bounds.size.width - px(2.)).max(px(0.));
        let cursor = line.x_for_index(self.caret);
        self.offset = if placeholder || !focused {
            px(0.)
        } else {
            self.offset
                .min(cursor)
                .max(cursor - width)
                .min((line.width - width).max(px(0.)))
        };
        let origin = point(bounds.left() - self.offset, bounds.top());
        let x = |i| origin.x + line.x_for_index(i);
        let selection = self.selection();
        w.with_content_mask(Some(ContentMask { bounds }), |w| {
            if focused && !selection.is_empty() {
                w.paint_quad(fill(
                    Bounds::from_corners(
                        point(x(selection.start), bounds.top()),
                        point(x(selection.end), bounds.bottom()),
                    ),
                    rgb(0x305484),
                ));
            }
            let _ = line.paint(origin, bounds.size.height, TextAlign::Left, None, w, cx);
            if focused {
                if let Some(marked) = &self.marked {
                    w.paint_quad(fill(
                        Bounds::new(
                            point(x(marked.start), bounds.bottom() - px(1.)),
                            size(x(marked.end) - x(marked.start), px(1.)),
                        ),
                        rgb(0x5c9eff),
                    ));
                }
                if selection.is_empty() {
                    w.paint_quad(fill(
                        Bounds::new(
                            point(origin.x + cursor, bounds.top() + px(1.)),
                            size(px(1.5), bounds.size.height - px(2.)),
                        ),
                        rgb(0xe5eaf2),
                    ));
                }
            }
        });
        self.last = Some((bounds, line));
    }
}

impl Focusable for InputBox {
    fn focus_handle(&self, _: &App) -> FocusHandle {
        self.focus.clone()
    }
}

impl Render for InputBox {
    fn render(&mut self, w: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
        if !self.watching {
            self.watching = true;
            cx.on_blur(&self.focus, w, |this, _, cx| {
                this.marked = None;
                this.drag = false;
                cx.notify();
            })
            .detach();
            cx.on_focus(&self.focus, w, |_, _, cx| cx.notify()).detach();
        }
        let view = cx.entity();
        div()
            .flex()
            .items_center()
            .w_full()
            .flex_1()
            .min_w_0()
            .h(px(38.))
            .min_h(px(38.))
            .rounded(px(6.))
            .px(px(12.))
            .bg(rgb(0x151515))
            .border_1()
            .border_color(rgb(if self.focused(w) { 0x5c9eff } else { 0x434343 }))
            .text_size(px(14.))
            .text_color(rgb(0xe5eaf2))
            .overflow_hidden()
            .track_focus(&self.focus)
            .cursor(CursorStyle::IBeam)
            .on_key_down(cx.listener(Self::key))
            .on_mouse_down(MouseButton::Left, cx.listener(Self::press))
            .on_mouse_up(MouseButton::Left, cx.listener(Self::release))
            .on_mouse_up_out(MouseButton::Left, cx.listener(Self::release))
            .on_mouse_move(cx.listener(Self::drag_to))
            .child(
                canvas(
                    |_, _, _| (),
                    move |bounds, _, w, cx| {
                        view.update(cx, |input, cx| input.paint(bounds, w, cx));
                    },
                )
                .w_full()
                .h(px(20.)),
            )
    }
}

impl EntityInputHandler for InputBox {
    fn text_for_range(
        &mut self,
        r: Range<usize>,
        actual: &mut Option<Range<usize>>,
        _: &mut Window,
        _: &mut Context<Self>,
    ) -> Option<String> {
        let bytes = self.bytes(r);
        *actual = Some(self.utf16(bytes.clone()));
        Some(self.value[bytes].to_owned())
    }
    fn selected_text_range(
        &mut self,
        _: bool,
        _: &mut Window,
        _: &mut Context<Self>,
    ) -> Option<UTF16Selection> {
        Some(UTF16Selection {
            range: self.utf16(self.selection()),
            reversed: self.caret < self.anchor,
        })
    }
    fn set_selected_text_range(&mut self, r: Range<usize>, w: &mut Window, cx: &mut Context<Self>) {
        let bytes = self.bytes(r);
        self.select(bytes.start, bytes.end, w, cx);
    }
    fn text_length_utf16(&mut self, _: &mut Window, _: &mut Context<Self>) -> Option<usize> {
        Some(self.value.encode_utf16().count())
    }
    fn marked_text_range(&self, _: &mut Window, _: &mut Context<Self>) -> Option<Range<usize>> {
        self.marked.clone().map(|r| self.utf16(r))
    }
    fn unmark_text(&mut self, w: &mut Window, cx: &mut Context<Self>) {
        self.marked = None;
        w.notify_text_input_changed(&self.focus);
        cx.notify();
    }
    fn replace_text_in_range(
        &mut self,
        r: Option<Range<usize>>,
        s: &str,
        w: &mut Window,
        cx: &mut Context<Self>,
    ) {
        self.replace(r, s, false, None, w, cx);
    }
    fn replace_and_mark_text_in_range(
        &mut self,
        r: Option<Range<usize>>,
        s: &str,
        selection: Option<Range<usize>>,
        w: &mut Window,
        cx: &mut Context<Self>,
    ) {
        self.replace(r, s, true, selection, w, cx);
    }
    fn bounds_for_range(
        &mut self,
        r: Range<usize>,
        bounds: Bounds<Pixels>,
        _: &mut Window,
        _: &mut Context<Self>,
    ) -> Option<Bounds<Pixels>> {
        let (_, line) = self.last.as_ref()?;
        let range = self.bytes(r);
        let x = |i| {
            (bounds.left() + line.x_for_index(i) - self.offset)
                .max(bounds.left())
                .min(bounds.right())
        };
        Some(Bounds::from_corners(
            point(x(range.start), bounds.top()),
            point(x(range.end), bounds.bottom()),
        ))
    }
    fn selection_bounds_for_range(
        &mut self,
        r: Range<usize>,
        bounds: Bounds<Pixels>,
        w: &mut Window,
        cx: &mut Context<Self>,
    ) -> Vec<Bounds<Pixels>> {
        self.bounds_for_range(r, bounds, w, cx)
            .into_iter()
            .collect()
    }
    fn character_index_for_point(
        &mut self,
        p: Point<Pixels>,
        _: &mut Window,
        _: &mut Context<Self>,
    ) -> Option<usize> {
        self.last.as_ref()?.0.localize(&p)?;
        Some(self.value[..self.pointer(p.x)].encode_utf16().count())
    }
}
