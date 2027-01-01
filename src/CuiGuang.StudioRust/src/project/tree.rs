use super::*;
#[cfg(test)]
mod tests;
use std::{
    collections::{HashMap, HashSet},
    os::windows::fs::MetadataExt,
};

// The first three queries also appear in the Favorites foldout.
pub const ASSET_TYPES: &[(&str, &str)] = &[
    ("所有材质", "t:Material"),
    ("所有模型", "t:Model"),
    ("所有预制体", "t:Prefab"),
    ("场景", "t:Scene"),
    ("脚本", "t:Script"),
    ("纹理", "t:Texture"),
    ("音频", "t:AudioClip"),
    ("视频", "t:VideoClip"),
    ("文件夹", "t:Folder"),
];

pub struct TreeRow {
    pub path: PathBuf,
    pub depth: usize,
    pub branch: bool,
    pub expanded: bool,
    pub file: Option<usize>,
}

pub struct Tree {
    pub rows: Vec<TreeRow>,
    expanded: HashSet<PathBuf>,
    // Navigation can change the set of rows without changing any files.
    // Directory snapshots and disclosure hints live until a watcher batch,
    // manual refresh or column mode change invalidates them.
    directories: HashMap<PathBuf, std::rc::Rc<[Entry]>>,
    branches: HashMap<PathBuf, bool>,
    cached_one_column: bool,
    // Positions in the unfiltered directory / index, or in rows for the single tree.
    pub expanded_models: HashMap<PathBuf, usize>,
    pub reveal: std::cell::Cell<Option<usize>>,
    pub scroll: UniformListScrollHandle,
    pub one_column: bool,
    pub favorites: bool,
    pub width: f32,
    pub zoom: f32,
    pub columns: std::cell::Cell<usize>,
    pub focus: bool,
    pub in_folder: bool,
    pub indexing: Option<gpui::Task<()>>,
    index: Option<Vec<Entry>>,
    delta: Option<(Vec<Entry>, Vec<PathBuf>)>,
    hits: std::cell::RefCell<Option<Search>>,
    pub restore_selection: Option<PathBuf>,
}

struct Search {
    term: String,
    under: Option<PathBuf>,
    hits: std::rc::Rc<[usize]>,
}

impl Default for Tree {
    fn default() -> Self {
        Self {
            rows: Vec::new(),
            expanded: HashSet::new(),
            directories: HashMap::new(),
            branches: HashMap::new(),
            cached_one_column: false,
            expanded_models: HashMap::new(),
            reveal: Default::default(),
            scroll: UniformListScrollHandle::new(),
            one_column: false,
            favorites: true,
            width: 204.,
            zoom: 0.51,
            columns: std::cell::Cell::new(1),
            focus: false,
            in_folder: false,
            indexing: None,
            index: None,
            delta: None,
            hits: Default::default(),
            restore_selection: None,
        }
    }
}

impl Tree {
    pub(super) fn reset_root(&mut self) {
        self.collapse();
        self.scroll = UniformListScrollHandle::new();
        self.focus = false;
    }

    pub fn toggle(&mut self, path: &Path) {
        if !self.expanded.remove(path) {
            self.expanded.insert(path.to_path_buf());
        }
    }

    pub fn collapse(&mut self) {
        self.expanded.clear();
        self.expanded_models.clear();
        self.reveal.set(None);
    }

    fn push_folder(&mut self, path: PathBuf, depth: usize, files: &mut Vec<Entry>) {
        let open = self.expanded.contains(&path);
        let children = open.then(|| {
            self.directories
                .entry(path.clone())
                .or_insert_with(|| Browser::read_entries(&path, !self.one_column).into())
                .clone()
        });
        // Only probe for the first visible child of a closed folder. Never
        // walk its descendants just to display a disclosure triangle.
        let branch = if let Some(children) = self.directories.get(&path) {
            !children.is_empty()
        } else {
            *self.branches.entry(path.clone()).or_insert_with(|| fs::read_dir(&path)
                .into_iter()
                .flatten()
                .flatten()
                .any(|item| {
                    (self.one_column || item.file_type().is_ok_and(|t| t.is_dir()))
                        && visible(&item, &item.file_name().to_string_lossy())
                }))
        };
        self.rows.push(TreeRow {
            path,
            depth,
            branch,
            expanded: open && branch,
            file: None,
        });
        for child in children.as_deref().unwrap_or_default() {
            if child.icon == "folder" {
                self.push_folder(child.path.clone(), depth + 1, files);
            } else {
                self.rows.push(TreeRow {
                    path: child.path.clone(),
                    depth: depth + 1,
                    branch: false,
                    expanded: false,
                    file: Some(files.len()),
                });
                files.push(child.clone());
            }
        }
    }
}

impl Browser {
    pub fn header_rows(&self) -> usize {
        self.shortcuts.rows(self.tree.favorites)
    }

    pub fn reveal_path(&self, path: &Path) {
        // Resolve to a visual row when rendering, once clip counts are known.
        self.tree
            .reveal
            .set(self.tree.rows.iter().position(|row| row.path == path));
    }

    pub fn toggle_model(&mut self, file: usize) {
        let Some(entry) = self.entries().get(file).filter(|e| e.icon == "cube") else {
            return;
        };
        let path = entry.path.clone();
        if self.tree.expanded_models.remove(&path).is_none() {
            let slot = if self.single_tree() {
                let Some(row) = self.tree.rows.iter().position(|row| row.file == Some(file)) else {
                    return;
                };
                row
            } else {
                file
            };
            self.tree.expanded_models.insert(path, slot);
        }
    }

    // Rebind by path after external additions, moves and folder folds. Keep
    // the steady-state cost of drawing proportional to the open models.
    fn reindex_models(&mut self) {
        if self.tree.expanded_models.is_empty() {
            return;
        }
        let old = std::mem::take(&mut self.tree.expanded_models);
        self.tree.expanded_models = if self.single_tree() {
            self.tree
                .rows
                .iter()
                .enumerate()
                .filter(|(_, row)| row.file.is_some() && old.contains_key(&row.path))
                .map(|(i, row)| (row.path.clone(), i))
                .collect()
        } else {
            self.entries()
                .iter()
                .enumerate()
                .filter(|(_, entry)| entry.icon == "cube" && old.contains_key(&entry.path))
                .map(|(i, entry)| (entry.path.clone(), i))
                .collect()
        };
    }
}

// Ignore transient files and reparse points (includes junctions). A project
// can contain a junction that points back to an ancestor of Assets.
pub(super) fn visible(entry: &fs::DirEntry, title: &str) -> bool {
    if title.starts_with('.') {
        return false;
    }
    let lower = title.to_ascii_lowercase();
    if lower.ends_with(".meta")
        || lower.ends_with(".tmp")
        || (lower.starts_with("~$") && lower.ends_with(".xlsx"))
    {
        return false;
    }
    entry
        .metadata()
        .is_ok_and(|meta| meta.file_attributes() & (0x400 | 0x2) == 0)
}

impl Entry {
    pub fn display_name(&self) -> &str {
        if self.icon == "folder" {
            return &self.title;
        }
        self.path
            .file_stem()
            .and_then(|s| s.to_str())
            .unwrap_or(&self.title)
    }

    pub fn matches(&self, term: &str) -> bool {
        let name = self.title.to_lowercase();
        term.split_whitespace()
            .all(|part| match part.strip_prefix("t:") {
                None => name.contains(part),
                Some("material") => self.icon == "sphere",
                Some("model") => self.icon == "cube",
                Some("prefab") => self.icon != "folder" && name.ends_with(".prefab"),
                Some("scene") => self.icon != "folder" && name.ends_with(".cgs"),
                Some("script") => self.icon == "script",
                Some("texture") => self.icon == "image",
                Some("audioclip") => self.media && self.icon == "audio",
                Some("videoclip") => self.media && self.icon == "video",
                Some("folder") => self.icon == "folder",
                Some(other) => self.icon == other,
            })
    }
}

impl Browser {
    pub fn read_current_directory(&mut self) {
        *self.tree.hits.get_mut() = None;
        self.files = Self::read_entries(&self.folder, false);
        self.reindex_models();
    }

    pub fn go(&mut self, path: PathBuf) {
        self.clear_cache();
        self.navigate(path);
    }

    pub fn navigate(&mut self, path: PathBuf) {
        self.shortcuts.folder_selected = false;
        self.tree.expanded_models.clear();
        self.scroll = UniformListScrollHandle::new();
        self.reveal.set(None);
        self.filter.clear();
        self.folder = path;
        if self.root.as_os_str().is_empty() {
            self.root = self.folder.clone();
        }
        for dir in self
            .folder
            .ancestors()
            .take_while(|p| p.starts_with(&self.root))
        {
            self.tree.expanded.insert(dir.to_path_buf());
        }
        self.rebuild_tree(true);
        self.reveal_path(&self.folder);
    }

    pub fn refresh(&mut self) {
        self.clear_cache();
        self.rebuild_tree(true);
    }

    fn clear_cache(&mut self) {
        self.tree.directories.clear();
        self.tree.branches.clear();
        *self.tree.hits.get_mut() = None;
        self.tree.restore_selection = None;
        self.tree.indexing = None;
        self.tree.index = None;
        self.tree.delta = None;
    }

    pub fn rebuild_tree(&mut self, mut read_folder: bool) {
        if self.tree.one_column != self.tree.cached_one_column {
            self.tree.directories.clear();
            self.tree.branches.clear();
            self.tree.cached_one_column = self.tree.one_column;
            read_folder = true;
        }
        while self.folder != self.root
            && self.folder.starts_with(&self.root)
            && !self.folder.is_dir()
        {
            self.folder.pop();
            self.shortcuts.folder_selected = false;
            read_folder = true;
        }
        if self.tree.one_column {
            self.files.clear();
        } else if read_folder {
            self.files = Self::read_entries(&self.folder, false);
        }
        if self.filter.is_empty() && (self.tree.one_column || read_folder) {
            *self.tree.hits.get_mut() = None;
        }
        self.tree.rows.clear();
        self.tree.reveal.set(None);
        self.tree.push_folder(self.root.clone(), 0, &mut self.files);
        if self.filter.is_empty() {
            self.reindex_models();
        }
    }

    pub fn entries(&self) -> &[Entry] {
        if self.filter.is_empty() {
            &self.files
        } else {
            self.tree.index.as_deref().unwrap_or_default()
        }
    }

    // The virtual list rerenders when any thumbnail finishes. Only rescan
    // names when the query, scope or backing directory snapshot changes.
    pub fn matches(&self) -> std::rc::Rc<[usize]> {
        let under = self.tree.in_folder.then_some(&self.folder);
        if let Some(cache) = self.tree.hits.borrow().as_ref()
            && self.filter == cache.term
            && under == cache.under.as_ref()
        {
            return cache.hits.clone();
        }
        let term = self.filter.to_lowercase();
        let hits: std::rc::Rc<[usize]> = self
            .entries()
            .iter()
            .enumerate()
            .filter(|(_, e)| {
                term.is_empty()
                    || (under.is_none_or(|folder| e.path.starts_with(folder)) && e.matches(&term))
            })
            .map(|(i, _)| i)
            .collect();
        *self.tree.hits.borrow_mut() = Some(Search {
            term: self.filter.clone(),
            under: under.cloned(),
            hits: hits.clone(),
        });
        hits
    }

    pub fn single_tree(&self) -> bool {
        self.tree.one_column && self.filter.is_empty() && !self.embedded
    }

    pub fn refresh_changed(&mut self, paths: &[PathBuf]) {
        if paths.is_empty() || paths.contains(&self.root) {
            self.refresh(); // FileSystemWatcher overflow
            return;
        }
        let changed: HashSet<_> = paths.iter().map(PathBuf::as_path).collect();
        let parents: HashSet<_> = changed.iter().filter_map(|p| p.parent()).collect();
        let dirty = |dir: &Path| {
            parents.contains(dir) || dir.ancestors().any(|p| changed.contains(p))
        };
        self.tree.directories.retain(|p, _| !dirty(p));
        self.tree.branches.retain(|p, _| !dirty(p));
        // Searching may be closed when files arrive. Coalesce batches until
        // the next search instead of discarding an already-built index.
        self.tree.indexing = None;
        self.tree.restore_selection = None;
        if let Some(index) = self.tree.index.take() {
            self.tree.delta = Some((index, paths.to_vec()));
        } else if let Some((_, pending)) = &mut self.tree.delta {
            pending.extend_from_slice(paths);
            if pending.len() > 65_536 {
                // A long inactive session should not retain an unbounded
                // event log. Fall back to a fresh background snapshot.
                self.tree.delta = None;
            }
        }
        if !self.filter.is_empty() {
            *self.tree.hits.get_mut() = None;
        }
        self.rebuild_tree(dirty(&self.folder));
    }

    fn build_index(root: PathBuf, delta: Option<(Vec<Entry>, Vec<PathBuf>)>) -> Vec<Entry> {
        let mut pending = Vec::new();
        let mut result = Vec::new();
        if let Some((mut prior, paths)) = delta {
            let changed: HashSet<_> = paths
                .into_iter()
                .filter(|p| {
                    p.starts_with(&root)
                        && p != &root
                        && !p
                            .extension()
                            .is_some_and(|e| e.eq_ignore_ascii_case("meta"))
                })
                .collect();
            let folders: HashSet<_> = prior
                .iter()
                .filter(|e| e.icon == "folder")
                .map(|e| e.path.clone())
                .collect();
            let parents: HashSet<_> = changed
                .iter()
                .filter_map(|p| p.parent())
                .filter(|parent| {
                    (*parent == root || folders.contains(*parent))
                        && !parent.ancestors().any(|p| changed.contains(p))
                })
                .collect();
            // Most updates touch a single file. Avoid walking and hashing
            // every ancestor of every entry unless a directory was moved.
            let removed_folders = changed.intersection(&folders).map(PathBuf::as_path).collect::<HashSet<_>>();
            prior.retain(|e| {
                !changed.contains(&e.path) && (removed_folders.is_empty() ||
                    !e.path.ancestors().any(|p| removed_folders.contains(p)))
            });
            result = prior;
            for parent in parents {
                for entry in Self::read_entries(parent, false) {
                    if !changed.contains(&entry.path) {
                        continue;
                    }
                    if entry.icon == "folder" {
                        pending.push(entry.path.clone());
                    }
                    result.push(entry);
                }
            }
        } else {
            pending.push(root);
        }
        while let Some(folder) = pending.pop() {
            for entry in Self::read_entries(&folder, false) {
                if entry.icon == "folder" {
                    pending.push(entry.path.clone());
                }
                result.push(entry);
            }
        }
        result.sort_by_cached_key(|e| (e.icon != "folder", e.title.to_lowercase()));
        result
    }

    // Build the project-wide search list only when the user starts a search.
    // Reuse it across keystrokes. Dropping the task on refresh / project
    // change prevents a late result from replacing the new project's index.
    pub fn ensure_index(&mut self, cx: &mut Context<Studio>) {
        if self.embedded
            || self.filter.is_empty()
            || self.tree.indexing.is_some()
            || self.tree.index.is_some()
        {
            return;
        }
        let root = self.root.clone();
        let delta = self.tree.delta.take();
        self.tree.indexing = Some(cx.spawn(async move |studio, cx| {
            let entries = cx
                .background_executor()
                .spawn(async move { Self::build_index(root, delta) })
                .await;
            let _ = studio.update(cx, |s, cx| {
                let browser = &mut s.session.assets;
                *browser.tree.hits.get_mut() = None;
                browser.tree.index = Some(entries);
                browser.tree.indexing = None;
                browser.reindex_models();
                if let Some(path) = browser.tree.restore_selection.take()
                    && !browser.filter.is_empty()
                    && s.session.selected_asset.is_none()
                {
                    s.session.selected_asset = browser
                        .entries()
                        .iter()
                        .position(|entry| entry.path == path);
                }
                cx.notify();
            });
        }));
    }
}
