use super::*;
use gpui::{linear_color_stop, linear_gradient};
use std::path::Path;

#[path = "project_clips.rs"]
mod clips;

const ROW: f32 = 21.;
const GRID: u32 = 0x191919;
const TILE_GAP: f32 = 8.;
const CAPTION: f32 = 40.;

// The catalog owns localized type names. Only the visual treatment is local
// to the browser, including for scene meshes which have no entry on disk.
fn asset_badge(
    entry: Option<&project::Entry>,
    symbol: &'static str,
) -> (&'static str, &'static str, u32) {
    let Some(entry) = entry else {
        return (symbol, "场景网格", 0x64c5dc);
    };
    if symbol == "folder" {
        return ("directory", "文件夹", 0xbac4ce);
    }
    let extension = project::resource_extension(&entry.path);
    let (shape, fallback, color) = match extension {
        Some(".cgstate") => ("animation", "", 0xb38ae8),
        Some(".cgclip" | ".cganim" | ".cgrig2d" | ".cgtimeline") => ("play", "", 0xe885b2),
        Some(".cgbp" | ".cgbt") => ("hierarchy", "", 0x579bf2),
        Some(".cgs" | ".cgworld") => ("scene", "", 0xe4ac57),
        Some(".cgfx") => ("light", "", 0xff8c56),
        _ => match symbol {
            "cube" => ("cube", "模型", 0x64c5dc),
            "wire" => ("wire", "预制体", 0x579bf2),
            "image" => ("image", "纹理", 0xe16e77),
            "sphere" => ("sphere", "材质", 0x75cc83),
            "script" => ("script", "脚本", 0x71adea),
            "audio" => ("audio", "音频", 0xb59ae7),
            "video" => ("video", "视频", 0xb59ae7),
            "layers" => ("layers", "项目", GOLD),
            "props" => ("props", "配置", 0x77c5b3),
            _ => (symbol, "文件", SOFT),
        },
    };
    (
        shape,
        extension
            .and_then(project::resource_label)
            .unwrap_or(fallback),
        color,
    )
}

fn folder_thumbnail(size: f32) -> Div {
    div()
        .relative()
        .size(px(size))
        .child(icon("directory", 0x788794, size))
        .child(
            div()
                .absolute()
                .top(px(size * 0.37))
                .left(px(size * 0.03))
                .w(px(size * 0.94))
                .h(px(size * 0.46))
                .rounded(px(size * 0.05))
                .border_t_1()
                .border_color(rgb(0xe1e6ea))
                .bg(linear_gradient(
                    180.,
                    linear_color_stop(rgb(0xcbd3db), 0.),
                    linear_color_stop(rgb(0x959faa), 1.),
                )),
        )
}

impl Studio {
    pub(crate) fn set_asset_search(&mut self, term: String) {
        self.session.assets.shortcuts.folder_selected = false;
        self.session.selected_asset = None;
        let a = &mut self.session.assets;
        if a.filter.is_empty() != term.is_empty() || a.embedded {
            a.tree.expanded_models.clear();
        }
        a.filter = term;
        a.tree.restore_selection = None;
        a.scroll = UniformListScrollHandle::new();
        a.reveal.set(None);
        if a.filter.is_empty() {
            a.tree.in_folder = false;
        }
    }

    pub(crate) fn browse_folder(&mut self, path: PathBuf) {
        self.select_asset(None);
        let a = &mut self.session.assets;
        a.embedded = false;
        a.navigate(path);
    }

    fn fold_directory(&mut self, path: &Path) {
        let a = &mut self.session.assets;
        a.tree.toggle(path);
        // Rebuilding a single-column tree can shift every subsequent file
        // index. Keep selection by path, including when the file disappears.
        let selected = self.selected_file().map(|e| e.path.clone());
        let a = &mut self.session.assets;
        a.rebuild_tree(false);
        self.session.selected_asset =
            selected.and_then(|p| a.entries().iter().position(|e| e.path == p));
    }

    fn asset_matches(&self) -> std::rc::Rc<[usize]> {
        let a = &self.session.assets;
        if a.embedded {
            let term = a.filter.to_lowercase();
            self.doc
                .nodes
                .iter()
                .enumerate()
                .filter(|(_, n)| n.meshes > 0 && n.name.to_lowercase().contains(&term))
                .map(|(i, _)| i)
                .collect()
        } else {
            a.matches()
        }
    }

    pub(crate) fn project_key(
        &mut self,
        k: &str,
        control: bool,
        w: &mut Window,
        cx: &mut Context<Self>,
    ) -> bool {
        let a = &self.session.assets;
        let clip = self.selected_model_part();
        if clip.is_some() && matches!((control, k), (true, "c") | (false, "enter")) {
            self.status = "这是模型子资源。要操作源文件，请先选中模型。".into();
            return true;
        }
        if control {
            match k {
                "f" => self.begin_text(Field::Asset, a.filter.clone()),
                "c" => self.act(Action::OrganizeAsset(project::AssetOp::Copy),w,cx),
                "x" => self.act(Action::OrganizeAsset(project::AssetOp::Cut),w,cx),
                "v" => self.act(Action::OrganizeAsset(project::AssetOp::Paste),w,cx),
                "d" => self.act(Action::OrganizeAsset(project::AssetOp::Duplicate),w,cx),
                "a" => {}
                _ => return false,
            }
            return true;
        }
        match k {
            "escape" if !a.filter.is_empty() => self.set_asset_search(String::new()),
            "backspace" if a.folder != a.root => {
                if let Some(parent) = a.folder.parent() {
                    self.browse_folder(parent.to_path_buf());
                }
            }
            "enter" if self.selected_file().is_some() => self.open_selected(w, cx),
            "delete" => self.act(Action::OrganizeAsset(project::AssetOp::Trash),w,cx),
            "f2" => self.act(Action::OrganizeAsset(project::AssetOp::Rename),w,cx),
            "up" | "down" | "right" | "left" if !a.embedded => {
                if (a.single_tree() || a.tree.zoom < 0.1)
                    && let Some(file) = self.session.selected_asset
                    && let Some(model) = self.selected_file().filter(|e| e.icon == "cube")
                {
                    let expanded = a.tree.expanded_models.contains_key(&model.path);
                    if (k == "left" && clip.is_some())
                        || (k == "right" && expanded && clip.is_none()
                            && self.model_part_count(&model.path) != 0)
                    {
                        if a.single_tree() {
                            a.reveal_path(&model.path);
                        } else {
                            a.reveal.set(Some(file));
                        }
                        self.pick_asset_row(file, (k == "right").then_some(0));
                        return true;
                    }
                    if (k == "right" && !expanded) || (k == "left" && expanded) {
                        self.fold_model(file, expanded);
                        return true;
                    }
                }
                if !a.single_tree() && (self.selected_file().is_some() || !a.filter.is_empty()) {
                    let hits = self.asset_matches();
                    let rows = self.clip_rows(Some(&hits));
                    let current = hits
                        .iter()
                        .position(|&i| Some(i) == self.session.selected_asset);
                    let shift = match k {
                        "up" => -(a.tree.columns.get() as isize),
                        "down" => a.tree.columns.get() as isize,
                        "left" => -1,
                        _ => 1,
                    };
                    if !hits.is_empty() {
                        let (pos, child) = current.map_or((0, None), |p| {
                            rows.step(rows.display(p, clip), shift, hits.len())
                        });
                        self.pick_asset_row(hits[pos], child);
                        self.session.assets.reveal.set(Some(hits[pos]));
                    }
                    return true;
                }
                let target = self.selected_file().map_or(&a.folder, |e| &e.path);
                let rows = &a.tree.rows;
                let i = rows.iter().position(|r| r.path == *target).unwrap_or(0);
                let Some(node) = rows.get(i) else {
                    return true;
                };
                let projected = self.clip_rows(None);
                let next = match k {
                    "left" if node.expanded => None,
                    "right" if node.branch && !node.expanded => None,
                    "left" => rows
                        .iter()
                        .rposition(|r| Some(r.path.as_path()) == node.path.parent())
                        .or(Some(i))
                        .map(|slot| (slot, None)),
                    "right" if !node.expanded => Some((i, clip)),
                    _ => Some(projected.step(
                        projected.display(i, clip),
                        if k == "up" { -1 } else { 1 },
                        rows.len(),
                    )),
                };
                if let Some((next, child)) = next {
                    let row = &rows[next];
                    a.reveal_path(&row.path);
                    if let Some(index) = row.file {
                        self.pick_asset_row(index, child);
                    } else {
                        let path = row.path.clone();
                        self.select_tree_folder(path, false);
                    }
                } else {
                    self.fold_directory(&node.path.clone());
                }
            }
            _ => return false,
        }
        true
    }

    fn select_tree_folder(&mut self, path: PathBuf, toggle: bool) {
        self.select_asset(None);
        let a = &mut self.session.assets;
        if a.embedded || !a.filter.is_empty() {
            self.browse_folder(path);
            return;
        }
        a.folder = path;
        a.shortcuts.folder_selected = true;
        if a.folder != a.root { a.shortcuts.visit(a.folder.clone()); }
        if toggle {
            a.tree.toggle(&a.folder);
            a.rebuild_tree(true);
        } else if !a.tree.one_column {
            a.read_current_directory();
        }
        a.scroll = UniformListScrollHandle::new();
    }

    pub(super) fn project_menu(
        &self,
        symbol: &'static str,
        kind: Menu,
        tip: &'static str,
        cx: &mut Context<Self>,
    ) -> Div {
        let anchor = std::rc::Rc::new(std::cell::Cell::new(None));
        let measure = anchor.clone();
        let add = symbol == "plus";
        div()
            .flex_none()
            .h(px(24.))
            .on_children_prepainted(move |items, _, _| {
                measure.set(items.first().map(Bounds::bottom_left))
            })
            .child(
                row()
                    .id(("project-menu", kind as usize))
                    .h_full()
                    .cursor_pointer()
                    .gap(px(4.))
                    .px(px(if add { 8. } else { 5. }))
                    .rounded(px(4.))
                    .when(add, |b| b.bg(rgb(0x237a43)))
                    .hover(|b| b.bg(rgb(if add { 0x299653 } else { HOVER })))
                    .tooltip(move |_, cx| cx.new(|_| Hint(tip)).into())
                    .child(icon(symbol, if add { 0xffffff } else { TEXT }, 15.))
                    .when(add, |b| {
                        b.child(label("添加", 0xffffff).font_weight(FontWeight::SEMIBOLD))
                            .child(icon("down", 0xffffff, 10.))
                    })
                    .on_click(cx.listener(move |s, _, w, cx| {
                        s.act_at(Action::Menu(kind), anchor.get(), w, cx)
                    })),
            )
    }

    fn project_tools(&self, width: f32, cx: &mut Context<Self>) -> Div {
        let bar = row()
            .h(px(36.))
            .flex_none()
            .px(px(8.))
            .gap(px(3.))
            .bg(rgb(PANEL))
            .overflow_hidden()
            .border_b_1()
            .border_color(rgb(EDGE));
        if let Some(Field::NewAsset(kind)) = self.session.text.as_ref().map(|t| t.field) {
            return bar.child(self.asset_input(kind, cx));
        }
        let a = &self.session.assets;
        let menu = self.asset_menu();
        let tip = match menu {
            Menu::Projects => "新建或打开项目后可添加资源",
            _ => "新建资源或文件夹",
        };
        bar.child(self.project_menu("plus", menu, tip, cx))
            .when(width >= 700. && !self.session.playing, |b| {
                b.child(row().id("browser-import").child(button(
                    "open",
                    "导入",
                    Action::Import,
                    false,
                    cx,
                )))
            })
            .child(divider())
            .child(self.breadcrumbs(width, cx))
            .when_some(
                self.selected_file()
                    .and_then(|e| asset_menu::apply_label(&e.path)),
                |b, text| {
                    b.child(button(
                        "plus",
                        if width < 740. { "应用" } else { text },
                        Action::ApplyAsset,
                        false,
                        cx,
                    ))
                },
            )
            .child(self.project_menu("type", Menu::AssetTypes, "按类型搜索", cx))
            .child(
                row()
                    .w(px((width * 0.29).clamp(122., 420.)))
                    .flex_none()
                    .child(self.search(true, cx)),
            )
            .child(
                row()
                    .id("favorites")
                    .h(px(24.))
                    .rounded(px(3.))
                    .cursor_pointer()
                    .px(px(4.))
                    .hover(|b| b.bg(rgb(HOVER)))
                    .tooltip(|_, cx| cx.new(|_| Hint("显示或隐藏收藏夹")).into())
                    .child(icon(
                        "star",
                        if a.tree.favorites { GOLD } else { MUTED },
                        14.,
                    ))
                    .on_click(cx.listener(|s, _, _, cx| {
                        let tree = &mut s.session.assets.tree;
                        tree.favorites = !tree.favorites;
                        tree.scroll.scroll_to_item(0, ScrollStrategy::Top);
                        cx.notify();
                    })),
            )
            .child(button("reset", "", Action::Refresh, false, cx))
    }

    fn folder_row(&self, i: usize, clip: Option<usize>, cx: &mut Context<Self>) -> AnyElement {
        let a = &self.session.assets;
        let header = a.header_rows();
        let base = row()
            .h(px(ROW))
            .w_full()
            .line_height(px(ROW))
            .gap(px(4.))
            .pr(px(3.))
            .overflow_hidden();
        if i == 0 {
            return base
                .id("favorites-root")
                .bg(rgb(HEAD))
                .hover(|b| b.bg(rgb(HOVER)))
                .pl(px(3.))
                .child(icon(
                    if a.tree.favorites { "down" } else { "right" },
                    SOFT,
                    12.,
                ))
                .child(icon("star", GOLD, 13.))
                .child(label("收藏夹", TEXT).font_weight(FontWeight::SEMIBOLD))
                .on_mouse_down(
                    MouseButton::Left,
                    cx.listener(|s, _, _, cx| {
                        let tree = &mut s.session.assets.tree;
                        tree.favorites = !tree.favorites;
                        cx.notify();
                    }),
                )
                .into_any_element();
        }
        let recent_header = if a.tree.favorites { 5 + a.shortcuts.pinned.len() } else { 1 };
        if i == recent_header {
            return base.id("recent-root")
                .bg(rgb(HEAD)).hover(|b| b.bg(rgb(HOVER))).pl(px(3.))
                .child(icon(if a.shortcuts.show_recent { "down" } else { "right" }, SOFT, 12.))
                .child(icon("history", SOFT, 13.))
                .child(label(format!("最近访问  {}",a.shortcuts.recent.len()),TEXT))
                .on_mouse_down(MouseButton::Left,cx.listener(|s,_,_,cx| {
                    let shortcuts = &mut s.session.assets.shortcuts;
                    shortcuts.show_recent = !shortcuts.show_recent;
                    shortcuts.save();
                    cx.notify();
                })).into_any_element();
        }
        if i < header && (i > recent_header || i <= a.shortcuts.pinned.len()) {
            let recent = i > recent_header;
            let path = if recent { &a.shortcuts.recent[i - recent_header - 1] }
                else { &a.shortcuts.pinned[i - 1] };
            let title = path.file_name().unwrap_or_default().to_string_lossy().into_owned();
            let tip = path.display().to_string();
            let path = path.clone();
            let context_path = path.clone();
            return base.id(("asset-link",i)).pl(px(18.)).cursor_pointer()
                .hover(|b| b.bg(rgb(HOVER)))
                .child(icon(if recent { "history" } else { "star" },if recent { MUTED } else { GOLD },12.))
                .child(label(title,TEXT).truncate())
                .tooltip(move |_,cx| cx.new(|_| FieldHint(tip.clone())).into())
                .on_mouse_down(MouseButton::Right,cx.listener(move |s,_,w,cx| {
                    cx.stop_propagation();
                    let label=if recent {"从最近访问移除"} else {"取消收藏"};
                    if commands::choose(std::iter::once(label),w).is_some() {
                        let links=&mut s.session.assets.shortcuts;
                        let list=if recent {&mut links.recent} else {&mut links.pinned};
                        list.retain(|p|p!=&context_path);
                        links.save();
                        cx.notify();
                    }
                }))
                .on_mouse_down(MouseButton::Left,cx.listener(move |s,_,_,cx| {
                    s.follow_shortcut(path.clone());
                    cx.notify();
                })).into_any_element();
        }
        if i < header {
            let i = i - a.shortcuts.pinned.len();
            let meshes = i == 4;
            let (name, query) = if meshes {
                ("场景网格", "")
            } else {
                project::ASSET_TYPES[i - 1]
            };
            let active = if meshes {
                a.embedded
            } else {
                !a.embedded && a.filter == query
            };
            return base
                .id(("favorite", i))
                .pl(px(32.))
                .when(active, |b| b.bg(rgb(CURRENT)))
                .when(!active, |b| b.hover(|b| b.bg(rgb(HOVER))))
                .child(icon(
                    if meshes { "wire" } else { "search" },
                    if active { TEXT } else { MUTED },
                    13.,
                ))
                .child(label(name, TEXT).truncate())
                .on_mouse_down(
                    MouseButton::Left,
                    cx.listener(move |s, _, _, cx| {
                        s.session.text = None;
                        s.session.assets.embedded = meshes;
                        s.set_asset_search(query.into());
                        cx.notify();
                    }),
                )
                .into_any_element();
        }
        let node = &a.tree.rows[i - header];
        let indent = 3. + node.depth as f32 * 14.;
        if let Some(file) = node.file {
            if let Some(index) = clip {
                return self.clip_item(file, index, true, 14., indent + 22., cx);
            }
            return self.asset_item(file, true, 14., 0., indent + 16., cx);
        }
        let path = node.path.clone();
        let title = path
            .file_name()
            .unwrap_or_default()
            .to_string_lossy()
            .into_owned();
        let active = !a.embedded
            && a.filter.is_empty()
            && path == a.folder
            && (!a.single_tree() || self.session.selected_asset.is_none());
        let arrow = path.clone();
        let menu = path.clone();
        let branch = node.branch;
        let expanded = node.expanded;
        base.id(("dir", i))
            .pl(px(indent))
            .when(active, |b| {
                b.bg(rgb(
                    if a.tree.focus && self.session.selected_asset.is_none() {
                        CURRENT
                    } else {
                        0x354657
                    },
                ))
            })
            .when(!active, |b| b.hover(|b| b.bg(rgb(HOVER))))
            .child(row().h_full().w(px(12.)).flex_none().when(branch, |b| {
                b.child(icon(if expanded { "down" } else { "right" }, SOFT, 12.))
                    .on_mouse_down(
                        MouseButton::Left,
                        cx.listener(move |s, _, _, cx| {
                            cx.stop_propagation();
                            s.fold_directory(&arrow);
                            cx.notify();
                        }),
                    )
            }))
            .child(icon(
                if expanded {
                    "directory-open"
                } else {
                    "directory"
                },
                if active { TEXT } else { 0xbac4ce },
                14.,
            ))
            .child(
                label(title, TEXT)
                    .when(node.depth == 0, |b| b.font_weight(FontWeight::SEMIBOLD))
                    .flex_1()
                    .truncate(),
            )
            .on_mouse_down(
                MouseButton::Right,
                cx.listener(move |s, _, w, cx| s.asset_context(Some(menu.clone()), None, w, cx)),
            )
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(move |s, e: &MouseDownEvent, _, cx| {
                    s.select_tree_folder(path.clone(), branch && e.click_count == 2);
                    cx.notify();
                }),
            )
            .into_any_element()
    }

    fn folder_tree(&self, cx: &mut Context<Self>) -> Div {
        let a = &self.session.assets;
        let header = a.header_rows();
        let rows = self.clip_rows(None);
        let len = header + rows.display(a.tree.rows.len(), None);
        if let Some(i) = a.tree.reveal.take()
            && let Some(node) = a.tree.rows.get(i)
        {
            let clip = if node.file == self.session.selected_asset {
                self.selected_model_part()
            } else {
                None
            };
            a.tree.scroll
                .scroll_to_item(header + rows.display(i, clip), ScrollStrategy::Nearest);
        }
        div()
            .min_h_0()
            .overflow_hidden()
            .bg(rgb(PANEL))
            .when(a.single_tree(), |b| b.flex_1())
            .when(!a.single_tree(), |b| b.flex_none().w(px(a.tree.width)))
            .child(
                gpui::uniform_list(
                    "project-tree",
                    len,
                    cx.processor(move |s, range: std::ops::Range<usize>, _, cx| {
                        range.map(|i| {
                            if i < header {
                                s.folder_row(i, None, cx)
                            } else {
                                let (slot, clip) = rows.resolve(i - header);
                                s.folder_row(header + slot, clip, cx)
                            }
                        }).collect::<Vec<_>>()
                    }),
                )
                .size_full()
                .track_scroll(&a.tree.scroll),
            )
    }

    fn asset_item(
        &self,
        i: usize,
        list: bool,
        size: f32,
        width: f32,
        indent: f32,
        cx: &mut Context<Self>,
    ) -> AnyElement {
        let a = &self.session.assets;
        let embedded = a.embedded;
        let entry = (!embedded).then(|| &a.entries()[i]);
        let model = entry.is_some_and(|e| e.icon == "cube");
        let expanded = model && entry.is_some_and(|e| a.tree.expanded_models.contains_key(&e.path));
        let (symbol, title, selected, tip) = if let Some(e) = entry {
            (
                e.icon,
                e.display_name().to_owned(),
                self.session.selected_asset == Some(i)
                    && (!expanded || self.selected_model_part().is_none()),
                e.path.display().to_string(),
            )
        } else {
            let n = &self.doc.nodes[i];
            (
                node_icon(n),
                n.name.clone(),
                self.doc.id == i,
                n.name.clone(),
            )
        };
        let (shape, kind, accent) = asset_badge(entry, symbol);
        let folder = symbol == "folder";
        let preview = entry
            .filter(|e| !folder && (!list || e.icon == "image"))
            .and_then(|e| {
                self.session.thumbnails.lookup(&a.root, &e.path, e.icon == "image", cx)
            });
        let icon_size = if list { size } else { (size * 0.64).round() };
        let glyph = if let Some((path, cache)) = preview {
            img(path)
                .image_cache(&cache)
                .size(px(size))
                .object_fit(gpui::ObjectFit::Contain)
                .with_fallback(move || icon(shape, accent, icon_size).into_any_element())
                .into_any_element()
        } else if folder && !list {
            folder_thumbnail(size).into_any_element()
        } else {
            icon(shape, accent, icon_size).into_any_element()
        };
        let drag = entry
            .filter(|e| !self.session.playing && e.icon != "folder")
            .map(|e| AssetDrag(e.path.clone(), None));
        let tip = match drag.as_ref().and_then(|a| asset_menu::apply_op(&a.0)) {
            Some("import") => format!("{tip}\n单击查看模型和动画 · 双击打开模型工作台 · 拖入关卡视口或右键添加到场景"),
            Some("instantiate") => format!("{tip}\n拖入关卡视口放置 · Ctrl 吸附 · Esc 取消"),
            Some("material") => format!("{tip}\n拖到视口中的模型上应用材质 · Esc 取消"),
            _ if !self.session.playing && entry.is_some_and(|e| e.icon == "cube") =>
                format!("{tip}\n单击查看模型和动画 · 双击打开模型工作台 · 保存为 GLB 后可拖入关卡视口"),
            _ if drag.is_some() && matches!(symbol, "audio" | "video" | "image" | "props") =>
                format!("{tip}\n拖到「细节」面板中对应的资源引用框"),
            _ => tip,
        };
        let body = if list {
            row()
                .w_full()
                .h(px(ROW))
                .gap(px(6.))
                .pl(px(indent))
                .pr(px(9.))
                .when(selected, |b| b.bg(rgb(CURRENT)))
                .child(glyph)
                .child(label(title, TEXT).flex_1().truncate())
                .when(!a.single_tree(), |b| {
                    b.child(label(kind, if selected { TEXT } else { SOFT }).text_size(px(11.)))
                })
        } else {
            column()
                .w(px(width))
                .h(px(size + CAPTION))
                .rounded(px(4.))
                .border_1()
                .border_color(rgb(if selected {
                    ACTIVE
                } else if folder {
                    GRID
                } else {
                    EDGE
                }))
                .when(!folder, |b| b.bg(rgb(HEAD)))
                .when(selected, |b| b.bg(rgb(CURRENT)))
                .child(
                    row()
                        .justify_center()
                        .h(px(size))
                        .flex_none()
                        .when(!folder, |b| {
                            b.bg(linear_gradient(
                                180.,
                                linear_color_stop(rgb(0x353537), 0.),
                                linear_color_stop(rgb(0x222224), 1.),
                            ))
                        })
                        .child(glyph),
                )
                .when(!folder, |b| {
                    b.child(div().h(px(3.)).flex_none().bg(rgb(accent)))
                })
                .child(
                    label(title, if selected { 0xffffff } else { TEXT })
                        .mx(px(5.))
                        .mt(px(2.))
                        .line_height(px(16.))
                        .when(folder, |b| b.text_center())
                        .truncate(),
                )
                .when(!folder, |b| {
                    b.child(
                        label(kind, if selected { TEXT } else { SOFT })
                            .mx(px(5.))
                            .text_size(px(10.))
                            .line_height(px(14.))
                            .truncate(),
                    )
                })
        };
        body.relative()
            .children(checks::asset_source_probe(self, entry, cx))
            .when(model, |b| b.child(self.model_arrow(i, expanded, list, indent, cx)))
            .id(("project-item", i))
            .flex_none()
            .overflow_hidden()
            .when(!selected, |b| {
                b.hover(|b| b.bg(rgb(HOVER)).border_color(rgb(SOFT)))
            })
            .tooltip(move |_, cx| cx.new(|_| FieldHint(tip.clone())).into())
            .when_some(drag, |b, asset| {
                let owner = cx.weak_entity();
                b.on_drag(asset, move |asset, _, _, cx| {
                    let owner = owner.clone();
                    // A previously previewed file may still cover the object's inspector.
                    let _ = owner.update(cx, |s, cx| {
                        if s.session.selected_asset.is_some() {
                            s.dismiss_media();
                            s.session.selected_asset = None;
                            cx.notify();
                        }
                    });
                    cx.new(|cx| {
                        // Covers release outside the window and aborted drags.
                        cx.on_release(move |_, cx| {
                            let _ = owner.update(cx, |s, _| s.cancel_placement());
                        }).detach();
                        asset.clone()
                    })
                })
            })
            .when(!embedded, |b| {
                b.on_mouse_down(
                    MouseButton::Right,
                    cx.listener(move |s, _, w, cx| {
                        let folder = s
                            .session
                            .assets
                            .entries()
                            .get(i)
                            .filter(|e| e.icon == "folder")
                            .map(|e| e.path.clone());
                        s.asset_context(folder, Some(i), w, cx);
                    }),
                )
            })
            // Wait for release so starting a drag never opens an asset preview.
            .on_mouse_down(MouseButton::Left, |_, _, cx| cx.stop_propagation())
            .on_click(
                cx.listener(move |s, e: &gpui::ClickEvent, w, cx| {
                    if embedded {
                        s.select(i);
                        s.reveal();
                        if e.click_count() == 2 {
                            s.act(Action::Focus, w, cx);
                        }
                    } else if let Some(file) = s.session.assets.entries().get(i) {
                        s.status = file.path.display().to_string();
                        s.pick_asset_row(i, None);
                        if e.click_count() == 2 {
                            s.open_selected(w, cx);
                        }
                    }
                    cx.notify();
                }),
            )
            .into_any_element()
    }

    fn breadcrumbs(&self, width: f32, cx: &mut Context<Self>) -> Div {
        let a = &self.session.assets;
        let mut path = row()
            .h(px(24.))
            .gap(px(3.))
            .min_w_0()
            .flex_1()
            .overflow_hidden();
        if a.embedded {
            return path
                .child(icon("wire", BLUE, 15.))
                .child(label("场景网格", TEXT));
        }
        if !a.filter.is_empty() {
            path = path.when(width >= 800., |b| b.child(label("搜索范围", SOFT).mr_1()));
            for (scoped, title) in [(false, "全部资源"), (true, "当前目录")] {
                path = path.child(
                    row()
                        .id(title)
                        .cursor_pointer()
                        .px(px(6.))
                        .h(px(22.))
                        .rounded(px(3.))
                        .when(scoped == a.tree.in_folder, |b| b.bg(rgb(CURRENT)))
                        .hover(|b| b.bg(rgb(HOVER)))
                        .child(label(title, TEXT))
                        .on_click(cx.listener(move |s, _, _, cx| {
                            s.session.assets.tree.in_folder = scoped;
                            s.session.assets.scroll = UniformListScrollHandle::new();
                            s.session.selected_asset = None;
                            cx.notify();
                        })),
                );
            }
            return path;
        }
        let mut ancestors: Vec<_> = a
            .folder
            .ancestors()
            .take_while(|p| p.starts_with(&a.root))
            .collect();
        ancestors.reverse();
        path = path.child(icon("directory-open", SOFT, 15.));
        // Keep the root and most recent folders reachable in narrow drawers.
        let keep = if width < 820. {
            2
        } else if width < 1150. {
            3
        } else {
            5
        };
        let skipped = ancestors.len().saturating_sub(keep);
        for (i, folder) in ancestors.iter().copied().enumerate() {
            if i > 0 && i <= skipped {
                if i == 1 {
                    let hidden: Vec<_> = ancestors[1..=skipped]
                        .iter()
                        .map(|dir| dir.to_path_buf())
                        .collect();
                    path = path.child(icon("chevron", MUTED, 11.)).child(
                        row()
                            .id("more-folders")
                            .h_full()
                            .px(px(4.))
                            .cursor_pointer()
                            .hover(|b| b.bg(rgb(HOVER)))
                            .child(icon("more", SOFT, 15.))
                            .on_click(cx.listener(move |s, _, window, cx| {
                                let names: Vec<_> = hidden
                                    .iter()
                                    .map(|dir| {
                                        dir.file_name()
                                            .unwrap_or_default()
                                            .to_string_lossy()
                                            .replace('&', "&&")
                                    })
                                    .collect();
                                if let Some(index) =
                                    commands::choose(names.iter().map(String::as_str), window)
                                {
                                    s.browse_folder(hidden[index].clone());
                                    cx.notify();
                                }
                            })),
                    );
                }
                continue;
            }
            let current = folder == a.folder;
            let name = folder
                .file_name()
                .unwrap_or(folder.as_os_str())
                .to_string_lossy()
                .into_owned();
            let dir = folder.to_owned();
            path = path
                .when(i != 0, |b| b.child(icon("chevron", MUTED, 11.)))
                .child(
                    row()
                        .id(("crumb", i))
                        .cursor_pointer()
                        .min_w_0()
                        .h_full()
                        .px(px(3.))
                        .rounded(px(3.))
                        .when(current, |b| b.font_weight(FontWeight::SEMIBOLD))
                        .hover(|b| b.bg(rgb(HOVER)))
                        .child(label(name, if current { TEXT } else { SOFT }).truncate())
                        .on_click(cx.listener(move |s, _, _, cx| {
                            s.browse_folder(dir.clone());
                            cx.notify();
                        })),
                );
        }
        path
    }

    fn asset_grid(&self, width: f32, hits: std::rc::Rc<[usize]>, cx: &mut Context<Self>) -> Div {
        let a = &self.session.assets;
        let list = a.tree.zoom < 0.1;
        let size = (24. + a.tree.zoom * 74.).round();
        let card_width = size + 30.;
        let columns = if list {
            1
        } else {
            ((width - TILE_GAP) / (card_width + TILE_GAP)).max(1.) as usize
        };
        a.tree.columns.set(columns);
        let rows = self.clip_rows(Some(&hits));
        let count = rows.display(hits.len(), None);
        if let Some(i) = a.reveal.take()
            && let Some(pos) = hits.iter().position(|&v| v == i)
        {
            let display = rows.display(pos, self.selected_model_part());
            a.scroll.scroll_to_item(display / columns, ScrollStrategy::Nearest);
        }
        let mut grid = column().flex_1().min_w_0().bg(rgb(GRID));
        let content = div()
            .flex_1()
            .min_h_0()
            .overflow_hidden()
            .when(!list, |b| b.px(px(TILE_GAP)).pt(px(TILE_GAP)))
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(|s, _, _, cx| {
                    s.select_asset(None);
                    cx.notify();
                }),
            );
        if count == 0 {
            let empty = if !a.filter.is_empty() && a.tree.indexing.is_some() {
                "正在搜索…"
            } else if a.filter.is_empty() && !a.embedded {
                "此文件夹为空"
            } else {
                "没有匹配的资源"
            };
            grid = grid.child(
                content.child(
                    row()
                        .size_full()
                        .justify_center()
                        .child(label(empty, MUTED)),
                ),
            );
        } else {
            grid = grid.child(
                content.child(
                    gpui::uniform_list(
                        "assets",
                        count.div_ceil(columns),
                        cx.processor(move |s, range: std::ops::Range<usize>, _, cx| {
                            s.session.thumbnails.reserve_visible(range.len(), columns);
                            range
                                .map(|line| {
                                    let mut cards = row()
                                        .when(list, |b| b.w(px(width.max(1.))))
                                        .items_start()
                                        .gap(px(TILE_GAP))
                                        .h(px(if list { ROW } else { size + CAPTION + TILE_GAP }));
                                    for slot in line * columns..((line + 1) * columns).min(count) {
                                        let (source, clip) = rows.resolve(slot);
                                        let file = hits[source];
                                        cards = cards.child(if let Some(clip) = clip {
                                            s.clip_item(file, clip, list, size, 31., cx)
                                        } else {
                                            s.asset_item(
                                                file, list, if list { 14. } else { size },
                                                card_width, 24., cx,
                                            )
                                        });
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
        grid
    }

    fn asset_view_button(&self, list: bool, cx: &mut Context<Self>) -> AnyElement {
        let (symbol, tip) = if list {
            ("list", "列表视图")
        } else {
            ("grid", "缩略图视图")
        };
        let current = (self.session.assets.tree.zoom < 0.1) == list;
        row()
            .id(("asset-view", list as usize))
            .h(px(20.))
            .px(px(5.))
            .rounded(px(3.))
            .cursor_pointer()
            .when(current, |b| b.bg(rgb(CURRENT)))
            .hover(|b| b.bg(rgb(HOVER)))
            .tooltip(move |_, cx| cx.new(|_| Hint(tip)).into())
            .child(icon(symbol, if current { TEXT } else { SOFT }, 14.))
            .on_click(cx.listener(move |s, _, _, cx| {
                // This view is already displaying the matching files. Changing
                // tile size should not rebuild the index or drop selection.
                if !current {
                    s.session.assets.tree.zoom = if list { 0. } else { 0.51 };
                    s.session.assets.reveal.set(s.session.selected_asset);
                    cx.notify();
                }
            }))
            .into_any_element()
    }

    fn project_footer(&self, count: usize, cx: &mut Context<Self>) -> Div {
        let a = &self.session.assets;
        let base = a.root.parent().unwrap_or(&a.root);
        let path = self.selected_file().map_or(&a.folder, |e| &e.path);
        let mut name = if a.embedded {
            "场景网格".into()
        } else {
            path.strip_prefix(base)
                .unwrap_or(path)
                .to_string_lossy()
                .replace('\\', "/")
        };
        if let Some(index) = self.selected_model_part()
            && let Some(clip) = self.session.models.info(path).and_then(|info| info.part(index))
        {
            name.push_str("  /  ");
            name.push_str(&clip.name);
        }
        let left = std::rc::Rc::new(std::cell::Cell::new(0f32));
        let origin = left.clone();
        row()
            .h(px(24.))
            .flex_none()
            .gap(px(4.))
            .px(px(7.))
            .border_t_1()
            .border_color(rgb(EDGE))
            .bg(rgb(PANEL))
            .child(
                label(format!("{count} 项"), TEXT)
                    .text_size(px(11.))
                    .flex_none(),
            )
            .child(divider())
            .child(label(name, SOFT).text_size(px(11.)).flex_1().truncate())
            .when(!a.single_tree(), |bar| {
                bar.child(self.asset_view_button(true, cx))
                    .child(self.asset_view_button(false, cx))
                    .child(
                        row()
                            .on_children_prepainted(move |items, _, _| {
                                if let Some(track) = items.first() {
                                    origin.set(f32::from(track.origin.x));
                                }
                            })
                            .id("asset-size")
                            .h_full()
                            .px(px(7.))
                            .cursor(CursorStyle::ResizeLeftRight)
                            .tooltip(|_, cx| {
                                cx.new(|_| Hint("拖动调整缩略图大小，拖到最左端切换为列表"))
                                    .into()
                            })
                            .child(
                                div()
                                    .relative()
                                    .w(px(72.))
                                    .h(px(2.))
                                    .bg(rgb(0x686868))
                                    .child(
                                        div()
                                            .w(gpui::relative(a.tree.zoom))
                                            .h_full()
                                            .bg(rgb(ACTIVE)),
                                    )
                                    .child(
                                        div()
                                            .absolute()
                                            .size(px(10.))
                                            .top(px(-4.))
                                            .left(px(a.tree.zoom * 72. - 5.))
                                            .rounded_full()
                                            .bg(rgb(TEXT))
                                            .border_1()
                                            .border_color(rgb(0x404040)),
                                    ),
                            )
                            .on_mouse_down(
                                MouseButton::Left,
                                cx.listener(move |s, e: &MouseDownEvent, _, cx| {
                                    let x = f32::from(e.position.x);
                                    let value = ((x - left.get()) / 72.).clamp(0., 1.);
                                    s.session.assets.tree.zoom = value;
                                    s.session.assets.reveal.set(s.session.selected_asset);
                                    s.session.resize = Some((4, x, value));
                                    cx.notify();
                                }),
                            ),
                    )
            })
    }

    pub(super) fn browser(&self, width: f32, cx: &mut Context<Self>) -> Div {
        let a = &self.session.assets;
        let mut body = div()
            .flex()
            .flex_1()
            .min_h_0()
            .overflow_hidden()
            .on_mouse_down(
                MouseButton::Right,
                cx.listener(|s, _, w, cx| s.asset_context(None, None, w, cx)),
            );
        let count;
        if a.single_tree() {
            count = a.tree.rows.len();
            body = body.child(self.folder_tree(cx));
        } else {
            let hits = self.asset_matches();
            count = hits.len();
            if !a.tree.one_column {
                body = body.child(self.folder_tree(cx)).child(self.resize(3, cx));
            }
            body = body.child(self.asset_grid(
                if a.tree.one_column {
                    width
                } else {
                    width - a.tree.width - 4.
                },
                hits,
                cx,
            ));
        }
        column()
            .flex_1()
            .min_h_0()
            .capture_any_mouse_down(cx.listener(|s, _, _, cx| {
                s.session.assets.tree.focus = true;
                cx.notify();
            }))
            .on_mouse_down_out(cx.listener(|s, _, _, cx| {
                if s.session.assets.tree.focus {
                    s.session.assets.tree.focus = false;
                    cx.notify();
                }
            }))
            .child(self.project_tools(width, cx))
            .child(body)
            .child(self.project_footer(count, cx))
    }
}
