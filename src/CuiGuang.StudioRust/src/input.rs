//! The currently active field is also GPUI's platform input handler.
//! Offsets crossing the Windows IME boundary count UTF-16 code units.
use super::*;
use gpui::{
    ClipboardItem, Div, ElementInputHandler, EntityInputHandler, Keystroke, UTF16Selection, canvas,
    div, rgb,
};
use std::ops::Range;

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Field {
    Component,
    Search,
    Details,
    LogSearch,
    Rename,
    RenameInTree,
    VariantName,
    Asset,
    Clip(model_inspector::Input),
    NewAsset(project::NewAsset),
    Property(usize, usize),
}

pub struct TextEdit {
    pub field: Field,
    multiline: bool,
    value: String,
    selection: Range<usize>,
    marked: Option<Range<usize>>,
}

fn offset(s: &str, pos: usize) -> usize {
    let mut units = 0;
    for (i, ch) in s.char_indices() {
        units += ch.len_utf16();
        if units > pos {
            return i;
        }
    }
    s.len()
}

impl TextEdit {
    fn utf16(&self, range: Range<usize>) -> Range<usize> {
        let at = |i| self.value[..i].encode_utf16().count();
        at(range.start)..at(range.end)
    }
    fn bytes(&self, range: Range<usize>) -> Range<usize> {
        offset(&self.value, range.start)..offset(&self.value, range.end.max(range.start))
    }
    fn replace(&mut self, range: Option<Range<usize>>, text: &str, composition: bool) {
        let replace = range
            .map(|r| self.bytes(r))
            .or(self.marked.take())
            .unwrap_or(self.selection.clone());
        let normalized;
        let text = if self.multiline && text.contains('\r') {
            normalized = text.replace("\r\n", "\n").replace('\r', "\n");
            &normalized[..]
        } else {
            text
        };
        let filtered: String = text
            .chars()
            .filter(|c| !c.is_control() || self.multiline && *c == '\n')
            .take(if self.multiline { 16384 } else { 1024 })
            .collect();
        let end = replace.start + filtered.len();
        self.marked = (composition && !filtered.is_empty()).then_some(replace.start..end);
        self.value.replace_range(replace, &filtered);
        self.selection = end..end;
    }
}

impl Studio {
    pub fn begin_text(&mut self, field: Field, value: String) {
        self.entry = None;
        let multiline = matches!(field, Field::Property(i, j)
            if self.doc.nodes[self.doc.id].properties[i].fields[j].kind == "uiText");
        self.session.text = Some(TextEdit {
            field,
            multiline,
            selection: 0..value.len(),
            value,
            marked: None,
        });
    }
    pub fn editing(&self, field: Field) -> bool {
        self.session.text.as_ref().is_some_and(|t| t.field == field)
    }
    pub fn finish_clip_input(&mut self) {
        if let Some(Field::Clip(input)) = self.session.text.as_ref().map(|t| t.field) {
            let edit = self.session.text.take().unwrap();
            self.session.models.set_input(input, edit.value);
        }
    }
    pub fn finish_asset_input(
        &mut self,
        submit: bool,
        window: &mut Window,
        cx: &mut Context<Self>,
    ) {
        if self.session.text.as_ref().is_some_and(|t| {
            matches!(t.field, Field::NewAsset(_)) && (!submit || t.marked.is_none())
        }) {
            let edit = self.session.text.take().unwrap();
            if let Field::NewAsset(kind) = edit.field
                && submit
            {
                self.create_asset(kind, edit.value);
            } else {
                self.status = "已取消创建资源。".into();
                self.failed = false;
            }
            self.text_changed(window, cx);
        }
    }
    pub fn editor_field(&self, cx: &mut Context<Self>) -> Div {
        let text = self.session.text.as_ref().unwrap();
        let mut value = text.value.clone();
        if text.selection.is_empty() {
            value.insert(text.selection.start, '│');
        }
        let focus = self.focus.clone();
        let view = cx.entity();
        div()
            .relative()
            .flex_1()
            .min_w_0()
            .overflow_hidden()
            .px_1()
            .bg(rgb(if text.selection.is_empty() {
                0x17191b
            } else {
                0x275384
            }))
            .text_color(rgb(0xffffff))
            .when(!text.multiline, |b| b.whitespace_nowrap())
            .child(value)
            .child(
                canvas(
                    |_, _, _| (),
                    move |bounds, _, window, cx| {
                        window.handle_input(&focus, ElementInputHandler::new(bounds, view), cx)
                    },
                )
                .absolute()
                .inset_0(),
            )
    }
    pub fn filter_components(&mut self) {
        if let Some(text) = &self.session.text {
            self.session.picker.filter(&text.value);
        }
    }
    pub fn set_detail_filter(&mut self, query: String) {
        if self.session.detail_filter != query {
            self.session.detail_filter = query;
            self.session.filtered_folds.clear();
            self.inspector.set_offset(gpui::point(px(0.), px(0.)));
        }
    }
    fn text_changed(&mut self, w: &mut Window, cx: &mut Context<Self>) {
        if let Some(text) = &self.session.text {
            if text.field == Field::Component {
                self.filter_components();
            } else if text.field == Field::Search {
                self.doc.set_filter(text.value.clone());
                self.tree = UniformListScrollHandle::new();
            } else if text.field == Field::Details {
                self.set_detail_filter(text.value.clone());
            } else if text.field == Field::LogSearch {
                self.session.log_view.query.clone_from(&text.value);
            } else if text.field == Field::Asset {
                self.set_asset_search(text.value.clone());
            }
        }
        w.notify_text_input_changed(&self.focus);
        cx.notify();
    }
    pub fn text_key(&mut self, key: &Keystroke, w: &mut Window, cx: &mut Context<Self>) {
        let Some(text) = self.session.text.as_mut() else {
            return;
        };
        if text.marked.is_some() {
            return;
        }
        if text.field == Field::Component {
            match key.key.as_str() {
                "up" | "down" => {
                    self.session.picker.navigate(key.key == "down");
                    cx.notify();
                    return;
                }
                "left" | "backspace" | "right" if text.value.is_empty() => {
                    if key.key == "right" {
                        self.session.picker.enter();
                    } else {
                        self.session.picker.back();
                    }
                    cx.notify();
                    return;
                }
                "enter" => {
                    self.pick_component(None);
                    cx.notify();
                    return;
                }
                _ => {}
            }
        }
        if matches!(text.field, Field::NewAsset(_)) {
            match (key.modifiers.control, key.key.as_str()) {
                (_, "enter" | "escape") => {
                    self.finish_asset_input(key.key == "enter", w, cx);
                    return;
                }
                (true, "s") => {
                    self.status = "按 Enter 确认资源名称或按 Esc 取消，然后保存场景。".into();
                    cx.notify();
                    return;
                }
                _ => {}
            }
        }
        let start = text.selection.start;
        let end = text.selection.end;
        let left = text.value[..start]
            .char_indices()
            .next_back()
            .map_or(0, |p| p.0);
        let right = end + text.value[end..].chars().next().map_or(0, char::len_utf8);
        match (key.modifiers.control, key.key.as_str()) {
            (false, "enter") if text.multiline && key.modifiers.shift => {
                text.replace(None, "\n", false);
            }
            (_, "enter") => {
                let edit = self.session.text.take().unwrap();
                let id = self.doc.id;
                match edit.field {
                    Field::VariantName => self.session.director.name = edit.value.trim().to_string(),
                    Field::Clip(input) => self.session.models.set_input(input, edit.value),
                    Field::Search => {
                        if let Some(&(index, _, _)) = self.doc.rows().first() {
                            self.select(index);
                        }
                    }
                    Field::Rename | Field::RenameInTree
                        if !edit.value.trim().is_empty()
                            && edit.value != self.doc.nodes[id].name =>
                    {
                        self.request(json!({"op":"rename","id":id,"name":edit.value.trim()}));
                    }
                    Field::Property(index, property) => {
                        let name = &self.doc.nodes[id].properties[index].fields[property].name;
                        self.request(json!({"op":"property","id":id,"index":index,"name":name,"value":edit.value}));
                    }
                    _ => {}
                }
            }
            (_, "escape") => {
                match text.field {
                    Field::Search => self.doc.set_filter(String::new()),
                    Field::Asset => self.set_asset_search(String::new()),
                    Field::Details => self.set_detail_filter(String::new()),
                    Field::LogSearch => self.session.log_view.query.clear(),
                    _ => {}
                }
                self.session.text = None;
            }
            (true, "a") => text.selection = 0..text.value.len(),
            (true, "c" | "x") if start < end => {
                cx.write_to_clipboard(ClipboardItem::new_string(
                    text.value[start..end].to_string(),
                ));
                if key.key == "x" {
                    text.replace(None, "", false);
                }
            }
            (true, "v") => {
                if let Some(value) = cx.read_from_clipboard().and_then(|data| data.text()) {
                    text.replace(None, &value, false);
                }
            }
            (_, "backspace" | "delete") => {
                if start == end {
                    text.selection = if key.key == "backspace" {
                        left..end
                    } else {
                        start..right
                    };
                }
                text.replace(None, "", false);
            }
            (_, "left" | "right" | "home" | "end") => {
                let pos = match key.key.as_str() {
                    "home" => 0,
                    "end" => text.value.len(),
                    "left" => {
                        if start < end {
                            start
                        } else {
                            left
                        }
                    }
                    _ => {
                        if start < end {
                            end
                        } else {
                            right
                        }
                    }
                };
                text.selection = pos..pos;
            }
            _ => return,
        }
        self.text_changed(w, cx);
    }
}

impl EntityInputHandler for Studio {
    fn text_for_range(
        &mut self,
        r: Range<usize>,
        actual: &mut Option<Range<usize>>,
        _: &mut Window,
        _: &mut Context<Self>,
    ) -> Option<String> {
        if self.accepts_game_input() {
            *actual = Some(0..0);
            return Some(String::new());
        }
        let t = self.session.text.as_ref()?;
        let range = t.bytes(r);
        *actual = Some(t.utf16(range.clone()));
        Some(t.value[range].to_owned())
    }
    fn selected_text_range(
        &mut self,
        _: bool,
        _: &mut Window,
        _: &mut Context<Self>,
    ) -> Option<UTF16Selection> {
        if self.accepts_game_input() {
            return Some(UTF16Selection { range: 0..0, reversed: false });
        }
        let t = self.session.text.as_ref()?;
        Some(UTF16Selection {
            range: t.utf16(t.selection.clone()),
            reversed: false,
        })
    }
    fn marked_text_range(&self, _: &mut Window, _: &mut Context<Self>) -> Option<Range<usize>> {
        let t = self.session.text.as_ref()?;
        Some(t.utf16(t.marked.clone()?))
    }
    fn unmark_text(&mut self, w: &mut Window, cx: &mut Context<Self>) {
        self.session.composing = false;
        if let Some(t) = &mut self.session.text {
            t.marked = None;
        }
        self.text_changed(w, cx);
    }
    fn replace_text_in_range(
        &mut self,
        r: Option<Range<usize>>,
        text: &str,
        w: &mut Window,
        cx: &mut Context<Self>,
    ) {
        if self.accepts_game_input() {
            self.session.composing = false;
            if !text.is_empty() {
                self.viewport.post(json!({"op":"text","text":text}));
            }
            return;
        }
        if let Some(t) = &mut self.session.text {
            t.replace(r, text, false);
        }
        self.text_changed(w, cx);
    }
    fn replace_and_mark_text_in_range(
        &mut self,
        r: Option<Range<usize>>,
        text: &str,
        _: Option<Range<usize>>,
        w: &mut Window,
        cx: &mut Context<Self>,
    ) {
        if self.accepts_game_input() {
            // The game owns the committed string. Keep interim IME candidates local.
            self.session.composing = !text.is_empty();
            return;
        }
        if let Some(t) = &mut self.session.text {
            t.replace(r, text, true);
        }
        self.text_changed(w, cx);
    }
    fn bounds_for_range(
        &mut self,
        _: Range<usize>,
        b: Bounds<Pixels>,
        w: &mut Window,
        _: &mut Context<Self>,
    ) -> Option<Bounds<Pixels>> {
        if self.accepts_game_input() {
            return Some(Bounds { origin: w.mouse_position(), size: size(px(1.), px(18.)) });
        }
        Some(b)
    }
    fn character_index_for_point(
        &mut self,
        _: Point<Pixels>,
        _: &mut Window,
        _: &mut Context<Self>,
    ) -> Option<usize> {
        let t = self.session.text.as_ref()?;
        Some(t.utf16(t.selection.clone()).end)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn ime_replaces_marked_text_and_handles_surrogate_pairs() {
        let mut t = TextEdit {
            field: Field::Rename,
            multiline: false,
            value: "灯🔆".into(),
            selection: 7..7,
            marked: None,
        };
        t.replace(None, "long", true);
        t.replace(None, "笼", false);
        assert_eq!(t.value, "灯🔆笼");
        t.replace(Some(1..3), "", false);
        assert_eq!(t.value, "灯笼");
    }

    #[test]
    fn only_canvas_text_accepts_multiline_paste() {
        let mut t = TextEdit {
            field: Field::Property(1, 0),
            multiline: true,
            value: String::new(),
            selection: 0..0,
            marked: None,
        };
        t.replace(None, "<b>灯</b>\r\n笼\r山", false);
        assert_eq!(t.value, "<b>灯</b>\n笼\n山");
        t.multiline = false;
        t.selection = 0..t.value.len();
        t.replace(None, "灯\r\n笼", false);
        assert_eq!(t.value, "灯笼");
    }
}
