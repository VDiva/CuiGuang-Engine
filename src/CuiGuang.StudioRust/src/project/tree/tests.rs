use super::*;
use std::sync::atomic::{AtomicUsize, Ordering};

struct Assets(PathBuf);

impl Assets {
    fn new(files: &[&str]) -> Self {
        static NEXT: AtomicUsize = AtomicUsize::new(0);
        let root = std::env::temp_dir().join(format!(
            "cuiguang-tree-{}-{}",
            std::process::id(),
            NEXT.fetch_add(1, Ordering::Relaxed)
        ));
        fs::create_dir(&root).unwrap();
        let assets = Self(root);
        for name in files {
            let path = assets.0.join(name);
            fs::create_dir_all(path.parent().unwrap()).unwrap();
            fs::write(path, []).unwrap();
        }
        assets
    }

    fn browse(&self) -> Browser {
        let mut browser = Browser::default();
        browser.go(self.0.clone());
        browser
    }
}

impl Drop for Assets {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

#[test]
fn native_models_are_expandable_and_project_switch_clears_old_branches() {
    let old = Assets::new(&["Assets/角色.CgModel", "Assets/桌子.glb"]);
    let new = Assets::new(&["Assets/角色.CgModel"]);
    let mut doc = Document::default();
    let mut browser = Browser::default();
    doc.project_root = old.0.clone();
    browser.load(&doc);
    browser.tree.one_column = false;
    let index = browser.files.iter().position(|f| f.title == "角色.CgModel").unwrap();
    let file = browser.files[index].path.clone();
    assert_eq!(browser.files[index].icon, "cube");
    assert!(browser.files[index].openable);
    browser.toggle_model(index);
    assert!(browser.tree.expanded_models.contains_key(&file));
    doc.project_root = new.0.clone();
    browser.load(&doc);
    assert!(browser.tree.expanded_models.is_empty());
    assert_eq!(browser.files[0].path, new.0.join("Assets/角色.CgModel"));
}

#[test]
fn asset_query_reuses_hits_until_scope_or_directory_changes() {
    let assets = Assets::new(&["Art/Top.cgmat", "Materials/Top.cgmat"]);
    let mut browser = assets.browse();
    let art = assets.0.join("Art");
    let mut all = Browser::read_entries(&art, false);
    all.extend(Browser::read_entries(&assets.0.join("Materials"), false));
    browser.tree.index = Some(all);
    browser.filter = "t:Material top".into();
    let hits = browser.matches();
    assert_eq!(hits.len(), 2);
    assert!(std::rc::Rc::ptr_eq(&hits, &browser.matches()));
    browser.tree.in_folder = true;
    browser.folder = art;
    assert_eq!(&*browser.matches(), &[0]);
    browser.refresh();
    assert!(browser.matches().is_empty());
    browser.filter.clear();
    assert_eq!(browser.matches().len(), 1);
}

#[test]
fn filesystem_changes_update_search_without_old_hits() {
    let assets = Assets::new(&["Art/Stone.cgmat", "Textures/Stone.png"]);
    let mut browser = assets.browse();
    browser.filter = "stone t:material".into();
    browser.tree.index = Some(Browser::build_index(assets.0.clone(), None));
    assert_eq!(browser.matches().len(), 1);
    let mut update = |paths: &[PathBuf]| {
        browser.refresh_changed(paths);
        assert!(browser.tree.delta.is_some());
        browser.tree.index = Some(Browser::build_index(
            assets.0.clone(),
            browser.tree.delta.take(),
        ));
        let fresh = Browser::build_index(assets.0.clone(), None);
        let paths = |items: &[Entry]| items.iter().map(|e| e.path.clone()).collect::<HashSet<_>>();
        assert_eq!(fresh.len(), browser.entries().len());
        assert_eq!(paths(&fresh), paths(browser.entries()));
        browser.matches().len()
    };
    let new_file = assets.0.join("Art/StoneCopy.cgmat");
    fs::write(&new_file, []).unwrap();
    assert_eq!(update(std::slice::from_ref(&new_file)), 2);
    let previous = assets.0.join("Art");
    let next = assets.0.join("Materials");
    fs::rename(&previous, &next).unwrap();
    assert_eq!(
        update(&[previous, next.clone(), next.join("StoneCopy.cgmat")]),
        2
    );
    let removed = next.join("Stone.cgmat");
    fs::remove_file(&removed).unwrap();
    assert_eq!(update(&[removed]), 1);
}

#[test]
fn folds_reuse_the_search_index_and_invalidate_only_changed_directories() {
    let assets = Assets::new(&["Art/Props/Stone.cgmat", "Textures/Stone.png"]);
    let mut browser = assets.browse();
    let art = assets.0.join("Art");
    let other = assets.0.join("Textures");
    browser.tree.index = Some(Browser::build_index(assets.0.clone(), None));
    let index = browser.tree.index.as_ref().unwrap().as_ptr();
    browser.tree.toggle(&art);
    browser.tree.toggle(&other);
    browser.rebuild_tree(false);
    let warm = browser.tree.directories[&art].clone();
    let unrelated = browser.tree.directories[&other].clone();
    browser.tree.toggle(&art);
    browser.rebuild_tree(false);
    browser.tree.toggle(&art);
    browser.rebuild_tree(false);
    assert!(std::rc::Rc::ptr_eq(&browser.tree.directories[&art], &warm));
    assert_eq!(index, browser.tree.index.as_ref().unwrap().as_ptr());
    let incoming = art.join("Incoming");
    fs::create_dir(&incoming).unwrap();
    let files = (0..90).map(|i| incoming.join(format!("New{i}.cgmat"))).collect::<Vec<_>>();
    for file in &files {
        fs::write(file, []).unwrap();
    }
    // Consecutive watcher packets arrive before the user starts a search.
    browser.refresh_changed(std::slice::from_ref(&incoming));
    browser.refresh_changed(&files);
    assert!(browser.tree.rows.iter().any(|r| r.path == incoming));
    assert!(std::rc::Rc::ptr_eq(&browser.tree.directories[&other], &unrelated));
    assert!(!std::rc::Rc::ptr_eq(&browser.tree.directories[&art], &warm));
    browser.filter = "new t:material".to_owned();
    assert!(browser.tree.delta.is_some());
    browser.tree.index = Some(Browser::build_index(assets.0.clone(), browser.tree.delta.take()));
    assert_eq!(browser.matches().len(), files.len());
    browser.refresh_changed(std::slice::from_ref(&assets.0));
    assert!(browser.tree.index.is_none() && browser.tree.delta.is_none());
}

#[test]
fn large_index_cache_and_external_insert() {
    use std::time::Instant;
    let assets = Assets::new(&["Incoming/.keep"]);
    let mut browser = assets.browse();
    let mut index = Browser::build_index(assets.0.clone(), None);
    for i in 0..50_000 {
        let title = format!("Stone_{i:05}.cgmat");
        index.push(Entry {
            path: assets.0.join("Materials").join(&title),
            title,
            icon: "sphere",
            openable: true,
            media: false,
        });
    }
    browser.tree.index = Some(index);
    browser.filter = "t:Material stone_00".into();
    let start = Instant::now();
    let hits = browser.matches();
    let first = start.elapsed();
    assert_eq!(hits.len(), 1000);
    let start = Instant::now();
    for _ in 0..10_000 {
        assert!(std::rc::Rc::ptr_eq(&hits, &browser.matches()));
    }
    let cached = start.elapsed();
    let added = assets.0.join("Incoming/Stone_00_New.cgmat");
    fs::write(&added, []).unwrap();
    let start = Instant::now();
    browser.refresh_changed(std::slice::from_ref(&added));
    browser.tree.index = Some(Browser::build_index(
        assets.0.clone(),
        browser.tree.delta.take(),
    ));
    let found = browser.matches();
    assert_eq!(found.len(), 1001);
    assert!(found.iter().any(|i| browser.entries()[*i].path == added));
    println!(
        "50,000 virtual assets, first query {first:?}, 10,000 cache hits {cached:?}, insert + update + query {:?} (1000 -> 1001)",
        start.elapsed()
    );
}

#[test]
fn shortcut_history_tracks_parent_moves_without_duplicates() {
    let mut s = Shortcuts::default();
    s.pinned.push("Art/Stone.cgmat".into());
    s.visit("Art/Stone.cgmat".into());
    s.visit("Art/Stone.cgmat".into());
    s.visit("Other/Clay.cgmat".into());
    s.relocated(Path::new("Art"), Path::new("Materials"));
    assert_eq!(s.pinned[0], Path::new("Materials/Stone.cgmat"));
    assert_eq!(s.recent.len(), 2);
    assert_eq!(s.recent[1], s.pinned[0]);
    s.show_recent = true;
    assert_eq!(s.rows(false), 4);
    assert_eq!(s.rows(true), 9);
    s.relocated(Path::new("Materials"), Path::new(""));
    assert!(s.pinned.is_empty());
    assert_eq!(s.recent.len(), 1);
}

#[test]
fn expanding_a_branch_keeps_the_folder_and_restores_nested_expansion() {
    let assets = Assets::new(&["Art/UI/图标/Play.png", "Scenes/Main.cgs"]);
    let mut browser = assets.browse();
    let art = assets.0.join("Art");
    let icons = art.join("UI/图标");
    assert_eq!(browser.tree.rows.len(), 3);
    assert!(browser.tree.rows[0].expanded);
    assert!(browser.tree.rows[1].branch && !browser.tree.rows[1].expanded);
    assert!(!browser.tree.rows[2].branch);

    browser.tree.toggle(&art);
    browser.refresh();
    assert_eq!(browser.folder, assets.0);
    assert_eq!(browser.tree.rows[2].path, art.join("UI"));
    assert_eq!(browser.tree.rows[2].depth, 2);
    assert!(!browser.tree.rows[2].expanded);

    browser.go(icons.clone());
    assert_eq!(browser.tree.rows[3].path, icons);
    assert_eq!(browser.tree.rows[3].depth, 3);
    assert!(!browser.tree.rows[3].branch);
    browser.tree.toggle(&art);
    browser.refresh();
    assert_eq!(browser.tree.rows.len(), 3);
    assert_eq!(browser.folder, icons);
    assert_eq!(browser.entries()[0].title, "Play.png");
    browser.tree.toggle(&art);
    browser.refresh();
    assert_eq!(browser.tree.rows[3].path, icons);
    browser.tree.collapse();
    browser.refresh();
    assert_eq!(browser.tree.rows.len(), 1);
    assert!(!browser.tree.rows[0].expanded);
}

#[test]
fn one_column_tracks_file_indices_when_folders_are_folded() {
    let assets = Assets::new(&["Scripts/Actor.cs", "Main.cgs"]);
    let mut browser = assets.browse();
    let scripts = assets.0.join("Scripts");
    assert!(!browser.single_tree());
    assert_eq!(browser.tree.rows.len(), 2);
    assert!(!browser.tree.rows[1].branch);
    assert_eq!(browser.entries()[0].path, scripts);

    browser.tree.one_column = true;
    browser.refresh();
    assert!(browser.single_tree());
    assert!(browser.tree.rows[1].branch);
    browser.tree.toggle(&scripts);
    browser.refresh();
    assert_eq!(browser.tree.rows.len(), 4);
    assert_eq!(browser.tree.rows[2].depth, 2);
    assert_eq!(browser.tree.rows[3].depth, 1);
    for row in &browser.tree.rows[2..] {
        assert_eq!(browser.entries()[row.file.unwrap()].path, row.path);
    }
    browser.tree.toggle(&scripts);
    browser.refresh();
    assert_eq!(browser.entries().len(), 1);
    assert_eq!(browser.tree.rows[2].file, Some(0));
    assert_eq!(browser.entries()[0].title, "Main.cgs");

    browser.tree.one_column = false;
    browser.refresh();
    assert!(browser.tree.rows.iter().all(|row| row.file.is_none()));
    assert_eq!(browser.entries().len(), 2);
}

#[test]
fn expanded_models_follow_file_positions_and_disappear_with_their_folder() {
    let assets = Assets::new(&["Art/Hero.gLb", "Art/Prop.fbx", "Scene.cgs"]);
    let mut browser = assets.browse();
    let art = assets.0.join("Art");
    let hero = art.join("Hero.gLb");
    let prop = art.join("Prop.fbx");
    browser.go(art.clone());
    browser.toggle_model(0);
    browser.toggle_model(1);
    assert_eq!(browser.tree.expanded_models[&hero], 0);
    assert_eq!(browser.tree.expanded_models[&prop], 1);
    fs::write(art.join("A.cs"), []).unwrap();
    browser.refresh();
    assert_eq!(browser.tree.expanded_models[&hero], 1);
    assert_eq!(browser.tree.expanded_models[&prop], 2);
    browser.toggle_model(2);
    browser.toggle_model(0);
    assert_eq!(browser.tree.expanded_models.len(), 1);

    browser.tree.one_column = true;
    browser.refresh();
    let row = browser.tree.expanded_models[&hero];
    assert_eq!(browser.tree.rows[row].path, hero);
    assert_eq!(browser.tree.rows[row].file, Some(1));
    browser.tree.toggle(&art);
    browser.refresh();
    assert!(browser.tree.expanded_models.is_empty());
}

#[test]
fn refresh_falls_back_to_the_nearest_surviving_folder_and_invalidates_search() {
    let assets = Assets::new(&["Art/UI/Icons/Arrow.png", "Art/Keep.mat"]);
    let mut browser = assets.browse();
    let art = assets.0.join("Art");
    browser.go(art.join("UI/Icons"));
    browser.tree.index = Some(browser.files.clone());
    fs::remove_dir_all(art.join("UI")).unwrap();
    browser.refresh();
    assert_eq!(browser.folder, art);
    assert!(browser.tree.index.is_none());
    assert_eq!(browser.entries()[0].title, "Keep.mat");
    assert_eq!(browser.tree.rows.len(), 2);
    assert!(!browser.tree.rows[1].branch);
    fs::remove_dir_all(&art).unwrap();
    browser.refresh();
    assert_eq!(browser.folder, assets.0);
    assert!(browser.entries().is_empty());
}

#[test]
fn hidden_and_temporary_entries_do_not_create_disclosure_triangles() {
    let assets = Assets::new(&[
        ".cache/Private.cs",
        "Empty/.cache/Private.cs",
        "Empty/.hidden",
        "Empty/Old.cs.META",
        "Empty/Draft.Tmp",
        "Empty/~$Table.xlsx",
        "Main.cgs.meta",
        "Main.cgs",
    ]);
    let mut browser = assets.browse();
    assert_eq!(browser.tree.rows.len(), 2);
    assert_eq!(browser.entries().len(), 2);
    assert!(!browser.tree.rows[1].branch);
    browser.tree.one_column = true;
    browser.refresh();
    assert!(!browser.tree.rows[1].branch);
    browser.go(assets.0.join("Empty"));
    assert!(!browser.tree.rows[1].branch);
    assert_eq!(browser.entries().len(), 1);
    assert_eq!(browser.entries()[0].title, "Main.cgs");
    browser.tree.one_column = false;
    browser.refresh();
    assert!(browser.entries().is_empty());
}

#[test]
fn material_favorite_combines_type_and_all_name_terms() {
    let assets = Assets::new(&[
        "Blue 木.cgmat",
        "Blue 木.02.cgmi",
        "Blue 木.png",
        "Blue 木.mat/Child.cs",
        "Blue Glass.mat",
        "Red 木.cgmat",
    ]);
    let browser = assets.browse();
    let query = format!("{}  木 BLUE", ASSET_TYPES[0].1).to_lowercase();
    let mut hits: Vec<_> = browser
        .entries()
        .iter()
        .filter(|entry| entry.matches(&query))
        .map(Entry::display_name)
        .collect();
    hits.sort();
    assert_eq!(hits, ["Blue 木", "Blue 木.02"]);
}
