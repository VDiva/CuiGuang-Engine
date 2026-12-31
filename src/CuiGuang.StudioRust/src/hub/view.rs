use super::*;
use crate::ui::{icon, logo};
use gpui::{Div, FontWeight, ObjectFit, Stateful, deferred, div, img, rgb, rgba};

const BG: u32 = 0x191919;
const PANEL: u32 = 0x242424;
const EDGE: u32 = 0x383838;
const TEXT: u32 = 0xeeeeee;
const MUTED: u32 = 0xadadad;
const BLUE: u32 = 0x70b5ff;
const GREEN: u32 = 0x6bd98a;

impl Pipeline {
    fn label(self) -> (&'static str, &'static str) {
        match self {
            Self::BuiltIn => ("内置渲染管线", "默认 · 兼容现有场景"),
            Self::Urp => ("URP 通用渲染管线", "前向渲染，优先保障性能"),
            Self::Hdrp => ("HDRP 高清渲染管线", "延迟渲染，增强光照与后处理"),
            Self::Toon => ("二次元渲染管线", "分层明暗与轮廓描边"),
        }
    }
}

fn row() -> Div {
    div().flex().flex_row().items_center()
}
fn col() -> Div {
    div().flex().flex_col()
}
fn text(s: impl Into<String>, size: f32, color: u32) -> Div {
    div()
        .whitespace_nowrap()
        .text_size(px(size))
        .text_color(rgb(color))
        .child(s.into())
}
fn heading(s: &str) -> Div {
    text(s, 19., TEXT).font_weight(FontWeight::SEMIBOLD)
}
fn button(
    id: &'static str,
    symbol: &'static str,
    title: &'static str,
    primary: bool,
) -> Stateful<Div> {
    let ink = if primary { 0xffffff } else { TEXT };
    row()
        .id(id)
        .h(px(38.))
        .px(px(16.))
        .gap(px(8.))
        .justify_center()
        .rounded(px(4.))
        .border_1()
        .flex_none()
        .border_color(rgb(if primary { 0x428ef3 } else { 0x474747 }))
        .bg(rgb(if primary { 0x246ec5 } else { 0x303030 }))
        .hover(move |d| d.bg(rgb(if primary { 0x3688f8 } else { 0x414141 })))
        .cursor_pointer()
        .when(!symbol.is_empty(), |d| d.child(icon(symbol, ink, 17.)))
        .child(text(title, 14., ink).font_weight(FontWeight::MEDIUM))
}
struct Tip(&'static str);
impl Render for Tip {
    fn render(&mut self, _: &mut Window, _: &mut Context<Self>) -> impl IntoElement {
        text(self.0, 12., TEXT)
            .font_family("Microsoft YaHei UI")
            .bg(rgb(0x141414))
            .border_1()
            .border_color(rgb(EDGE))
            .rounded(px(5.))
            .px_2()
            .py_1()
    }
}
fn tool(id: (&'static str, usize), symbol: &str, hint: &'static str, color: u32) -> Stateful<Div> {
    row()
        .id(id)
        .justify_center()
        .size(px(32.))
        .flex_none()
        .rounded(px(5.))
        .cursor_pointer()
        .hover(|s| s.bg(rgb(0x414141)))
        .tooltip(move |_, cx| cx.new(|_| Tip(hint)).into())
        .child(icon(symbol, color, 17.))
}

impl Hub {
    fn header(&self, maximized: bool, cx: &mut Context<Self>) -> Div {
        let title = row()
            .flex_1()
            .h_full()
            .window_control_area(gpui::WindowControlArea::Drag)
            .gap(px(11.))
            .child(logo(32.))
            .child(text("淬光 Studio", 20., TEXT).font_weight(FontWeight::SEMIBOLD))
            .child(div().w(px(1.)).h(px(19.)).mx(px(5.)).bg(rgb(0x404040)))
            .child(text("项目中心", 15., MUTED));
        let mut bar = row()
            .h(px(64.))
            .pl(px(26.))
            .flex_none()
            .justify_between()
            .border_b_1()
            .border_color(rgb(EDGE))
            .bg(rgb(0x141414))
            .child(title);
        if self.create {
            bar = bar.child(
                button("return", "back", "返回项目列表", false)
                    .on_click(cx.listener(|s, _, w, cx| s.back(w, cx))),
            );
        } else {
            bar = bar.child(
                row()
                    .gap(px(12.))
                    .child(
                        button("open", "open", "打开项目", false)
                            .tooltip(|_, cx| {
                                cx.new(|_| Tip("打开 .cgproject 文件    Ctrl+O")).into()
                            })
                            .on_click(cx.listener(|s, _, w, cx| s.pick(false, w, cx))),
                    )
                    .child(
                        button("new", "plus", "新建项目", true)
                            .tooltip(|_, cx| cx.new(|_| Tip("选择 2D 或 3D 模板    Ctrl+N")).into())
                            .on_click(cx.listener(|s, _, w, cx| s.choose(Template::Three, w, cx))),
                    ),
            );
        }
        bar.child(
            col()
                .h_full()
                .ml(px(24.))
                .child(crate::ui::caption_buttons(maximized)),
        )
    }

    fn card(&self, index: usize, cx: &mut Context<Self>) -> impl IntoElement + use<> {
        let kind = if index == 0 {
            Template::Two
        } else {
            Template::Three
        };
        let selected = self.create && self.template == kind;
        let (symbol, caption, ink) = if index == 0 {
            ("layers", "正交相机  ·  XY 网格", 0x91f8de)
        } else {
            ("wire", "透视相机  ·  地面与主光", 0xe0c2ff)
        };
        let badge = row()
            .justify_center()
            .size(px(28.))
            .rounded_full()
            .bg(if selected {
                rgb(0x3086fa)
            } else {
                rgba(0x121a2d82)
            })
            .when(selected, |d| d.child(icon("check", 0xffffff, 18.)))
            .when(!self.create, |d| d.child(icon("arrow", 0xffffff, 16.)))
            .when(self.create && !selected, |d| {
                d.border_1().border_color(rgba(0xffffffcc))
            });
        div()
            .id(("hub-template", index))
            .relative()
            .flex_1()
            .min_w_0()
            .h_full()
            .rounded(px(6.))
            .overflow_hidden()
            .bg(rgb(if index == 0 { 0x17374b } else { 0x342752 }))
            .border_2()
            .border_color(if selected {
                rgb(0x69afff)
            } else {
                rgba(0xffffff18)
            })
            .cursor_pointer()
            .hover(|s| s.border_color(rgb(0x87bfff)))
            .child(
                img(self.art[index].clone())
                    .absolute()
                    .rounded(px(10.))
                    .inset_0()
                    .size_full()
                    .object_fit(ObjectFit::Fill),
            )
            .child(
                col()
                    .relative()
                    .px(px(23.))
                    .py(px(18.))
                    .size_full()
                    .justify_center()
                    .gap(px(8.))
                    .child(icon(symbol, ink, 25.))
                    .child(
                        text(format!("{} 项目", kind.title()), 24., 0xffffff)
                            .font_weight(FontWeight::BOLD),
                    )
                    .child(text(caption, 13., 0xe0e9f8)),
            )
            .child(div().absolute().right(px(12.)).top(px(12.)).child(badge))
            .on_click(cx.listener(move |s, _, w, cx| s.choose(kind, w, cx)))
    }

    fn templates(&self, cx: &mut Context<Self>) -> Div {
        col()
            .gap(px(16.))
            .flex_none()
            .child(heading(if self.create {
                "选择项目模板"
            } else {
                "快速创建"
            }))
            .child(
                row()
                    .flex_none()
                    .gap(px(18.))
                    .w_full()
                    .h(px(152.))
                    .child(self.card(0, cx))
                    .child(self.card(1, cx)),
            )
    }

    fn project_row(&self, i: usize, cx: &mut Context<Self>) -> impl IntoElement + use<> {
        let entry = &self.library.entries[i];
        let two = entry.kind.eq_ignore_ascii_case("2d");
        let color = if two { GREEN } else { 0xb8a3ff };
        let path = entry.path.clone();
        let present = !entry.missing;
        let dir = path
            .parent()
            .unwrap_or(&path)
            .to_string_lossy()
            .into_owned();
        let pinned = entry.pinned;
        let description = col()
            .gap(px(4.))
            .flex_1()
            .min_w_0()
            .overflow_hidden()
            .child(
                text(&entry.name, 15., if present { TEXT } else { MUTED })
                    .truncate()
                    .font_weight(FontWeight::MEDIUM),
            )
            .child(text(dir, 12., MUTED).truncate());
        let selected = path.clone();
        let open = row()
            .id(("project", i))
            .h_full()
            .flex_1()
            .min_w_0()
            .cursor_pointer()
            .gap(px(14.))
            .child(
                row()
                    .size(px(38.))
                    .rounded(px(8.))
                    .flex_none()
                    .justify_center()
                    .bg(rgb(if two { 0x1e4144 } else { 0x373153 }))
                    .child(icon(if two { "layers" } else { "wire" }, color, 22.)),
            )
            .child(description)
            .child(
                text(
                    if !present {
                        "文件缺失"
                    } else if two {
                        "2D"
                    } else {
                        "3D"
                    },
                    13.,
                    if present { color } else { 0xffb691 },
                )
                .w(px(92.))
                .flex_none(),
            )
            .child(
                text(library::time_label(entry.time), 13., MUTED)
                    .w(px(125.))
                    .flex_none(),
            )
            .on_click(cx.listener(move |s, _, w, cx| s.launch(&selected, w, cx)));
        let pin = path.clone();
        let location = path.clone();
        let actions = row()
            .gap(px(4.))
            .child(
                tool(
                    ("pin", i),
                    "pin",
                    if pinned {
                        "取消置顶"
                    } else {
                        "置顶项目"
                    },
                    if pinned { BLUE } else { MUTED },
                )
                .on_click(cx.listener(move |s, _, _, cx| {
                    s.error = s.library.pin(&pin).err().unwrap_or_default();
                    cx.notify();
                })),
            )
            .child(
                tool(("folder", i), "folder", "在文件资源管理器中显示", MUTED).on_click(
                    cx.listener(move |s, _, _, cx| {
                        if location.is_file() {
                            cx.reveal_path(&location)
                        } else {
                            s.error = "找不到该项目文件。".into();
                            cx.notify();
                        }
                    }),
                ),
            )
            .child(
                tool(("forget", i), "close", "从列表移除，保留磁盘文件", MUTED).on_click(
                    cx.listener(move |s, _, _, cx| {
                        s.error = s.library.forget(&path).err().unwrap_or_default();
                        cx.notify();
                    }),
                ),
            );
        row()
            .id(("recent", i))
            .h(px(72.))
            .flex_none()
            .px(px(18.))
            .gap(px(14.))
            .border_t_1()
            .border_color(rgb(EDGE))
            .hover(|s| s.bg(rgb(0x303030)))
            .child(open)
            .child(actions)
    }

    fn recent(&self, cx: &mut Context<Self>) -> Div {
        let matches = self.matches(cx);
        let mut list = col().id("projects").flex_1().min_h_0().overflow_y_scroll();
        if matches.is_empty() {
            list = list.child(
                col()
                    .flex_1()
                    .items_center()
                    .justify_center()
                    .gap(px(10.))
                    .py(px(22.))
                    .child(icon("folder", MUTED, 32.))
                    .child(text(
                        if !self.search.read(cx).text().is_empty() {
                            "未找到匹配的项目"
                        } else if self.pinned {
                            "暂无置顶项目"
                        } else {
                            "选择上方模板创建项目，或打开已有项目"
                        },
                        14.,
                        MUTED,
                    )),
            );
        }
        for i in matches.iter().copied() {
            list = list.child(self.project_row(i, cx));
        }
        let filter = row()
            .id("filter")
            .gap(px(6.))
            .rounded(px(6.))
            .px(px(11.))
            .h(px(36.))
            .cursor_pointer()
            .when(self.pinned, |s| s.bg(rgb(0x213955)))
            .hover(|s| s.bg(rgb(0x343434)))
            .child(icon("pin", if self.pinned { BLUE } else { MUTED }, 15.))
            .child(text("仅置顶", 13., if self.pinned { BLUE } else { MUTED }))
            .on_click(cx.listener(|s, _, _, cx| {
                s.pinned = !s.pinned;
                cx.notify();
            }));
        col()
            .flex_1()
            .min_h_0()
            .gap(px(14.))
            .child(
                row()
                    .justify_between()
                    .flex_none()
                    .child(
                        row().gap(px(10.)).child(heading("最近项目")).child(
                            text(matches.len().to_string(), 13., MUTED)
                                .px(px(8.))
                                .py(px(2.))
                                .rounded(px(9.))
                                .bg(rgb(0x353535)),
                        ),
                    )
                    .child(
                        row()
                            .gap(px(12.))
                            .child(filter)
                            .child(row().w(px(246.)).child(self.search.clone())),
                    ),
            )
            .child(
                col()
                    .flex_1()
                    .min_h_0()
                    .overflow_hidden()
                    .bg(rgb(PANEL))
                    .border_1()
                    .border_color(rgb(EDGE))
                    .rounded(px(10.))
                    .child(
                        row()
                            .h(px(37.))
                            .px(px(18.))
                            .flex_none()
                            .gap(px(14.))
                            .bg(rgb(0x292929))
                            .child(text("项目名称", 12., MUTED).flex_1())
                            .child(text("模板", 12., MUTED).w(px(92.)))
                            .child(text("最近使用", 12., MUTED).w(px(125.)))
                            .child(text("操作", 12., MUTED).w(px(104.)).pl(px(5.))),
                    )
                    .child(list),
            )
    }

    fn pipeline_picker(&self, w: &Window, cx: &mut Context<Self>) -> Div {
        let (label, hint) = self.pipeline.label();
        let expanded = self.pipeline_menu.is_some();
        let focused = self.pipeline_focus.is_focused(w);
        let button = row()
            .id("hub-pipeline")
            .track_focus(&self.pipeline_focus)
            .size_full()
            .rounded(px(6.))
            .px(px(12.))
            .gap(px(12.))
            .bg(rgb(0x151515))
            .border_1()
            .border_color(rgb(if focused || expanded {
                0x5c9eff
            } else {
                0x434343
            }))
            .cursor_pointer()
            .hover(|b| b.bg(rgb(0x202020)))
            .child(text(label, 14., TEXT).flex_1())
            .child(text(hint, 12., MUTED))
            .child(icon("down", TEXT, 14.))
            // The Hub handles Enter/Space itself. Avoid GPUI's second, synthetic
            // keyboard click on key-up by handling only pointer presses here.
            .on_mouse_down(
                gpui::MouseButton::Left,
                cx.listener(move |s, _, w, cx| {
                    if !s.busy {
                        s.pipeline_focus.focus(w, cx);
                        s.pipeline_menu = (!expanded).then_some(s.pipeline);
                        cx.notify();
                    }
                }),
            );
        row()
            .relative()
            .flex_1()
            .h(px(38.))
            .child(button)
            .when_some(self.pipeline_menu, |field, active| {
                // The field sits near the bottom edge even at the minimum window height.
                let mut menu = col()
                    .absolute()
                    .left_0()
                    .bottom(px(42.))
                    .w_full()
                    .occlude()
                    .rounded(px(6.))
                    .p(px(4.))
                    .shadow_lg()
                    .bg(rgb(0x282828))
                    .border_1()
                    .border_color(rgb(0x505050))
                    .on_mouse_down_out(cx.listener(|s, _, _, cx| {
                        s.pipeline_menu = None;
                        cx.notify();
                    }));
                for (i, choice) in Pipeline::ALL.into_iter().enumerate() {
                    let (title, hint) = choice.label();
                    menu = menu.child(
                        row()
                            .id(("hub-pipeline-item", i))
                            .h(px(38.))
                            .flex_none()
                            .gap(px(9.))
                            .px(px(9.))
                            .rounded(px(4.))
                            .cursor_pointer()
                            .when(choice == active, |b| b.bg(rgb(0x254362)))
                            .hover(|b| b.bg(rgb(0x34597c)))
                            .child(div().size(px(16.)).when(choice == self.pipeline, |d| {
                                d.child(icon("check", BLUE, 16.))
                            }))
                            .child(text(title, 14., TEXT).flex_1())
                            .child(text(hint, 12., MUTED))
                            .on_click(cx.listener(move |s, _, w, cx| {
                                s.select_pipeline(choice, w, cx);
                            })),
                    );
                }
                field.child(deferred(menu))
            })
    }

    fn form(&self, w: &Window, compact: bool, cx: &mut Context<Self>) -> Div {
        let name = self.name.read(cx).text();
        let base = self.location.read(cx).text();
        let path = Path::new(base).join(name);
        let warning = target(base, name).err();
        let disabled = warning.is_some() || self.busy;
        let button_title = if self.busy {
            "正在创建…"
        } else {
            "创建并打开"
        };
        col()
            .flex_1()
            .min_h_0()
            .gap(px(if compact { 10. } else { 15. }))
            .child(heading("项目设置"))
            .child(
                col()
                    .bg(rgb(PANEL))
                    .rounded(px(10.))
                    .border_1()
                    .border_color(rgb(EDGE))
                    .px(px(23.))
                    .py(px(if compact { 13. } else { 23. }))
                    .gap(px(if compact { 10. } else { 17. }))
                    .child(
                        row()
                            .gap(px(14.))
                            .child(text("项目名称", 14., TEXT).w(px(88.)).flex_none())
                            .child(self.name.clone()),
                    )
                    .child(
                        row()
                            .gap(px(14.))
                            .child(text("保存位置", 14., TEXT).w(px(88.)).flex_none())
                            .child(self.location.clone())
                            .child(
                                button("location", "folder", "浏览…", false)
                                    .on_click(cx.listener(|s, _, w, cx| s.pick(true, w, cx))),
                            ),
                    )
                    .child(
                        row()
                            .gap(px(14.))
                            .child(text("渲染管线", 14., TEXT).w(px(88.)).flex_none())
                            .child(self.pipeline_picker(w, cx)),
                    )
                    .child(
                        row()
                            .gap(px(14.))
                            .child(text("项目目录", 13., MUTED).w(px(88.)).flex_none())
                            .child(
                                text(
                                    warning.unwrap_or_else(|| path.display().to_string()),
                                    13.,
                                    if disabled && !self.busy {
                                        0xffbc8b
                                    } else {
                                        MUTED
                                    },
                                )
                                .flex_1()
                                .truncate(),
                            ),
                    ),
            )
            .child(div().flex_1())
            .child(
                row()
                    .justify_end()
                    .flex_none()
                    .gap(px(12.))
                    .child(
                        button("cancel", "", "取消", false)
                            .on_click(cx.listener(|s, _, w, cx| s.back(w, cx))),
                    )
                    .child(
                        button("submit", "check", button_title, true)
                            .when(disabled, |b| b.opacity(0.55))
                            .on_click(cx.listener(|s, _, w, cx| s.submit(w, cx))),
                    ),
            )
    }
}

impl Render for Hub {
    fn render(&mut self, w: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
        let compact = w.viewport_size().height < px(if self.create { 728. } else { 690. });
        let content = if self.create {
            self.form(w, compact, cx)
        } else {
            self.recent(cx)
        };
        let footer = if self.pipeline_menu.is_some() {
            row().child(text(
                "↑ ↓ 选择管线      Enter 确认      Esc 关闭",
                12.,
                MUTED,
            ))
        } else if !self.error.is_empty() {
            row().child(text(&self.error, 13., 0xffaa94).truncate())
        } else if self.create && self.pipeline_focus.is_focused(w) {
            row().child(text("Enter 展开管线列表      Tab 切换输入框", 12., MUTED))
        } else if self.create {
            row().child(text("Enter 创建项目      Esc 返回", 12., MUTED))
        } else {
            row()
                .justify_between()
                .child(
                    row()
                        .gap(px(7.))
                        .child(icon("open", MUTED, 15.))
                        .child(text("可将项目文件或文件夹拖到这里", 12., MUTED)),
                )
                .child(
                    row()
                        .id("directory")
                        .gap(px(6.))
                        .cursor_pointer()
                        .child(icon("folder", BLUE, 15.))
                        .child(text("打开项目文件夹…", 13., BLUE))
                        .on_click(cx.listener(|s, _, w, cx| s.pick(true, w, cx))),
                )
        };
        col()
            .size_full()
            .font_family("Microsoft YaHei UI")
            .text_size(px(14.))
            .bg(rgb(BG))
            .text_color(rgb(TEXT))
            .track_focus(&self.focus)
            .on_key_down(cx.listener(Self::key))
            .on_drop(cx.listener(|s, files: &gpui::ExternalPaths, w, cx| {
                if let [path] = files.paths() {
                    if s.create && path.is_dir() {
                        s.location
                            .update(cx, |f, cx| f.set(path.to_string_lossy().into_owned(), cx));
                    } else if !s.create {
                        s.launch(path, w, cx);
                    } else {
                        s.error = "请拖入保存项目的父目录。".into();
                    }
                } else {
                    s.error = "一次只能选择一个项目。".into();
                }
                cx.notify();
            }))
            .child(self.header(w.is_maximized(), cx))
            .child(
                col()
                    .flex_1()
                    .min_h_0()
                    .px(px(40.))
                    .pt(px(if compact { 14. } else { 26. }))
                    .gap(px(if compact { 14. } else { 26. }))
                    .child(self.templates(cx))
                    .child(content),
            )
            .child(
                footer
                    .px(px(40.))
                    .h(px(if compact { 42. } else { 56. }))
                    .flex_none(),
            )
    }
}
