use super::*;
use serde::{Deserialize, Serialize};
use std::hash::{DefaultHasher, Hash, Hasher};

#[derive(Clone, Copy)]
pub enum AssetOp {
    Rename,
    Copy,
    Cut,
    Paste,
    Duplicate,
    Trash,
    Restore,
    Favorite,
    ClearRecent,
}

#[derive(Clone)]
struct Source {
    path: PathBuf,
    guid: String,
}

impl Source {
    fn new(path: PathBuf) -> Self {
        let mut sidecar = path.as_os_str().to_owned();
        sidecar.push(".meta");
        let guid = fs::symlink_metadata(&sidecar)
            .ok()
            .filter(|metadata| metadata.is_file() && metadata.len() <= 1024 * 1024)
            .and_then(|_| fs::read(sidecar).ok())
            .and_then(|data| serde_json::from_slice::<Value>(&data).ok())
            .and_then(|value| {
                value
                    .get("Guid")
                    .or_else(|| value.get("guid"))?
                    .as_str()
                    .map(str::to_owned)
            })
            .unwrap_or_default()
            .replace('-', "");
        Self { path, guid }
    }
}

#[derive(Default, Serialize, Deserialize)]
#[serde(default)]
pub struct Shortcuts {
    pub pinned: Vec<PathBuf>,
    pub recent: Vec<PathBuf>,
    pub show_recent: bool,
    #[serde(skip)]
    pub folder_selected: bool,
    #[serde(skip)]
    file: Option<PathBuf>,
    #[serde(skip)]
    clip: Option<(Source, bool)>,
    #[serde(skip)]
    rename: Option<Source>,
}

fn remap(path: &mut PathBuf, from: &Path, to: &Path) {
    if let Ok(rest) = path.strip_prefix(from) {
        *path = if rest.as_os_str().is_empty() {
            to.into()
        } else {
            to.join(rest)
        };
    }
}

impl Document {
    // Organizer commands return only the changed paths. Keep the scene's edit
    // links up to date until the next full inspector message arrives.
    pub(crate) fn remap_model_sources(&mut self, from: &Path, to: &Path) {
        if from.as_os_str().is_empty() {
            return;
        }
        for node in &mut self.nodes {
            if let Some(path) = &mut node.model_source
                && path.starts_with(from)
            {
                if to.as_os_str().is_empty() {
                    node.model_source = None;
                } else {
                    remap(path, from, to);
                }
            }
        }
    }
}

impl Shortcuts {
    pub fn load(root: &Path) -> Self {
        let Some(home) = std::env::var_os("LOCALAPPDATA") else {
            return Self::default();
        };
        let mut hash = DefaultHasher::new();
        root.to_string_lossy().to_lowercase().hash(&mut hash);
        let file = PathBuf::from(home)
            .join("CuiGuang/Studio/Shortcuts")
            .join(format!("{:016x}.json", hash.finish()));
        let mut state: Self = fs::read(&file)
            .ok()
            .and_then(|bytes| serde_json::from_slice(&bytes).ok())
            .unwrap_or_default();
        for list in [&mut state.pinned, &mut state.recent] {
            list.retain(|p| {
                p.starts_with(root)
                    && !p
                        .components()
                        .any(|p| matches!(p, std::path::Component::ParentDir))
                    && p.exists()
            });
        }
        state.file = Some(file);
        state
    }

    pub fn save(&self) {
        let Some(file) = &self.file else { return };
        let temp = file.with_extension(format!("{}.tmp", std::process::id()));
        if let Ok(bytes) = serde_json::to_vec(self)
            && fs::create_dir_all(file.parent().unwrap()).is_ok()
            && fs::write(&temp, bytes).is_ok()
        {
            let _ = fs::rename(temp, file);
        }
    }

    pub fn visit(&mut self, path: PathBuf) {
        if self.recent.first() == Some(&path) {
            return;
        }
        self.recent.retain(|item| item != &path);
        self.recent.insert(0, path);
        self.recent.truncate(12);
        self.save();
    }

    pub fn relocated(&mut self, from: &Path, to: &Path) {
        for list in [&mut self.pinned, &mut self.recent] {
            if to.as_os_str().is_empty() {
                list.retain(|p| !p.starts_with(from));
            } else {
                for path in list.iter_mut() {
                    remap(path, from, to);
                }
            }
        }
        if let Some((source, _)) = &mut self.clip
            && source.path.starts_with(from)
        {
            if to.as_os_str().is_empty() {
                self.clip = None;
            } else {
                remap(&mut source.path, from, to);
            }
        }
        self.save();
    }

    pub fn rows(&self, favorites: bool) -> usize {
        usize::from(favorites) * (4 + self.pinned.len())
            + 2
            + if self.show_recent {
                self.recent.len()
            } else {
                0
            }
    }
}

impl Studio {
    pub(crate) fn asset_target(&self) -> Option<PathBuf> {
        let a = &self.session.assets;
        if a.embedded || self.doc.project_root.as_os_str().is_empty() {
            return None;
        }
        self.selected_file()
            .map(|entry| entry.path.clone())
            .or_else(|| {
                (a.shortcuts.folder_selected && a.folder != a.root).then(|| a.folder.clone())
            })
    }

    pub(crate) fn organizer_menu(
        &self,
        kind: Menu,
        target: Option<&Path>,
    ) -> Vec<native_menu::Item> {
        use AssetOp::*;
        use native_menu::{Item, command};
        let a = &self.session.assets;
        let mut entries = asset_menu::items(target.filter(|_| self.selected_file().is_some()));
        if self.doc.project_root.as_os_str().is_empty() || self.session.playing {
            return entries;
        }
        let mut actions = Vec::new();
        let button = |title: &str, op| command(title, Action::OrganizeAsset(op));
        if let Some(path) = target {
            actions.push(button(
                if a.shortcuts.pinned.iter().any(|p| p == path) {
                    "取消收藏"
                } else {
                    "添加到收藏夹"
                },
                Favorite,
            ));
            actions.push(button("重命名…\tF2", Rename));
            actions.push(button("复制资源\tCtrl+C", Copy));
            actions.push(button("剪切资源\tCtrl+X", Cut));
            actions.push(button("创建副本\tCtrl+D", Duplicate));
            actions.push(button("移入回收站…\tDelete", Trash));
            actions.push(Item::Separator);
        }
        if let Some((_, cut)) = &a.shortcuts.clip {
            actions.push(button(
                if *cut {
                    "移动到此文件夹…\tCtrl+V"
                } else {
                    "粘贴到此文件夹\tCtrl+V"
                },
                Paste,
            ));
        }
        actions.push(button("还原上次删除的资源…", Restore));
        if !a.shortcuts.recent.is_empty() {
            actions.push(button("清空最近访问", ClearRecent));
        }
        actions.push(Item::Separator);
        let at = if matches!(kind, Menu::AssetContext) {
            entries
                .iter()
                .position(|i| matches!(i, Item::Separator))
                .map_or(0, |i| i + 1)
        } else {
            0
        };
        entries.splice(at..at, actions);
        entries
    }

    fn send_asset_op(&mut self, action: &str, source: Source, name: &str, folder: PathBuf) {
        if self.session.busy || self.session.playing || self.saving || self.loading {
            return;
        }
        self.status = "正在整理项目资源…".into();
        self.request(json!({"op":"organizeAsset","root":self.doc.project_root,
            "path":source.path,"guid":source.guid,"action":action,"name":name,"folder":folder}));
    }

    pub(crate) fn organize_asset(&mut self, op: AssetOp, w: &Window, cx: &mut Context<Self>) {
        use AssetOp::*;
        if self.session.playing
            || self.session.busy
            || self.loading
            || self.saving
            || self.doc.project_root.as_os_str().is_empty()
        {
            return;
        }
        let folder = self.session.assets.folder.clone();
        if matches!(op, ClearRecent) {
            let shortcuts = &mut self.session.assets.shortcuts;
            shortcuts.recent.clear();
            shortcuts.save();
            return;
        }
        if matches!(op, Restore) {
            if commands::confirm(
                w,
                "还原项目回收站中最近删除的资源及其元数据？同名文件不会被覆盖。",
            ) {
                self.send_asset_op(
                    "restore",
                    Source {
                        path: PathBuf::new(),
                        guid: String::new(),
                    },
                    "",
                    folder,
                );
            }
            return;
        }
        if matches!(op, Paste) {
            if let Some((source, cut)) = self.session.assets.shortcuts.clip.clone() {
                if cut
                    && !commands::confirm(
                        w,
                        &format!(
                            "将「{}」移动到「{}」？\n资源标识和元数据会一起移动。",
                            source.path.display(),
                            folder.display()
                        ),
                    )
                {
                    return;
                }
                self.send_asset_op(if cut { "move" } else { "copy" }, source, "", folder);
            }
            return;
        }
        if self.selected_model_part().is_some() && matches!(op, Rename | Cut | Duplicate | Trash) {
            self.error("这是模型子资源，请先选中模型本身。");
            return;
        }
        let Some(path) = self.asset_target() else {
            return;
        };
        let filename = path
            .file_name()
            .unwrap_or_default()
            .to_string_lossy()
            .into_owned();
        match op {
            Rename => {
                let stem = if path.is_dir() {
                    filename
                } else {
                    path.file_stem()
                        .unwrap_or_default()
                        .to_string_lossy()
                        .into_owned()
                };
                self.session.assets.shortcuts.rename = Some(Source::new(path));
                self.status = "输入新名称，扩展名将保留。Enter 确认，Esc 取消。".into();
                self.begin_text(Field::NewAsset(NewAsset::Rename), stem);
            }
            Favorite => {
                let a = &mut self.session.assets;
                if let Some(i) = a.shortcuts.pinned.iter().position(|p| p == &path) {
                    a.shortcuts.pinned.remove(i);
                } else {
                    a.shortcuts.pinned.insert(0, path);
                    a.tree.favorites = true;
                    a.tree.scroll.scroll_to_item(0, ScrollStrategy::Top);
                }
                a.shortcuts.save();
            }
            Copy | Cut => {
                if matches!(op, Copy) {
                    cx.write_to_clipboard(gpui::ClipboardItem::new_string(
                        path.display().to_string(),
                    ));
                }
                self.session.assets.shortcuts.clip = Some((Source::new(path), matches!(op, Cut)));
                self.status = format!(
                    "已{}「{}」，在目标目录按 Ctrl+V。",
                    if matches!(op, Cut) {
                        "剪切"
                    } else {
                        "复制"
                    },
                    filename
                );
            }
            Duplicate => {
                let parent = path.parent().unwrap_or(&folder).to_path_buf();
                self.send_asset_op("copy", Source::new(path), "", parent);
            }
            Trash => {
                if commands::confirm(
                    w,
                    &format!(
                        "将「{}」及其元数据移入项目回收站？\n所含文件也将移入。可从内容浏览器还原。",
                        path.display()
                    ),
                ) {
                    self.send_asset_op("trash", Source::new(path), "", folder);
                }
            }
            _ => {}
        }
    }

    pub(super) fn rename_asset(&mut self, value: String) {
        let Some(source) = self.session.assets.shortcuts.rename.clone() else {
            return;
        };
        self.session.assets.pending = Some((NewAsset::Rename, value.clone()));
        self.session.text = None;
        self.send_asset_op("rename", source, &value, PathBuf::new());
    }

    pub(crate) fn asset_organized(&mut self, data: &Value) {
        let action = data["action"].as_str().unwrap_or_default();
        let path = PathBuf::from(data["path"].as_str().unwrap_or_default());
        let source = PathBuf::from(data["source"].as_str().unwrap_or_default());
        self.dismiss_media();
        let a = &mut self.session.assets;
        a.pending = None;
        a.shortcuts.rename = None;
        if matches!(action, "move" | "rename" | "trash") {
            self.doc.remap_model_sources(&source, &path);
            a.shortcuts.relocated(&source, &path);
            if action == "move" {
                a.shortcuts.clip = None;
            }
        }
        a.shortcuts.folder_selected = false;
        self.session.thumbnails.changed(
            &[source.clone(), path.clone()]
                .into_iter()
                .filter(|p| !p.as_os_str().is_empty())
                .collect::<Vec<_>>(),
        );
        self.session.selected_asset = None;
        if action == "trash" {
            a.refresh();
            self.log("已移入项目回收站，可从「添加」菜单还原。");
        } else if let Some(parent) = path.parent() {
            a.embedded = false;
            a.go(parent.to_owned());
            self.session.selected_asset = a.files.iter().position(|e| e.path == path);
            a.reveal.set(self.session.selected_asset);
            if a.single_tree() {
                a.reveal_path(&path);
            }
            self.log(format!(
                "已{}   {}",
                match action {
                    "rename" => "重命名",
                    "move" => "移动",
                    "restore" => "还原",
                    _ => "复制",
                },
                path.display()
            ));
        }
    }

    pub(crate) fn follow_shortcut(&mut self, path: PathBuf) {
        if path.is_dir() {
            self.browse_folder(path.clone());
            self.session.assets.shortcuts.folder_selected = true;
            self.session.assets.shortcuts.visit(path);
            return;
        }
        if !path.is_file() {
            self.error("资源已移走或删除。");
            return;
        }
        if let Some(parent) = path.parent() {
            self.browse_folder(parent.to_path_buf());
            let a = &mut self.session.assets;
            self.session.selected_asset = a.files.iter().position(|e| e.path == path);
            a.reveal.set(self.session.selected_asset);
            if a.single_tree() {
                a.reveal_path(&path);
            }
            a.shortcuts.visit(path);
        }
    }
}
