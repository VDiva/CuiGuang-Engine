use super::*;
use std::{collections::BTreeSet, path::Path};

fn model_dependency(path: &Path) -> bool {
    path.extension().and_then(|x|x.to_str()).is_some_and(|ext| matches!(
        ext.to_ascii_lowercase().as_str(),
        "bin" | "png" | "jpg" | "jpeg" | "bmp" | "webp" | "ktx2"
    ))
}

pub(super) fn supported(path: &Path) -> bool {
    let Some(ext) = path.extension().and_then(|x| x.to_str()) else {
        return false;
    };
    matches!(
        ext.to_ascii_lowercase().as_str(),
        "obj" | "glb" | "gltf" | "fbx" | "cgmodel" | "cgmat"
            | "cgmi"
            | "cgvolume"
            | "cgfx"
            | "cgclip"
            | "cgstate"
            | "cganim"
            | "cgrig2d"
            | "cgbp"
            | "cgbt"
            | "cgbb"
            | "cgdialogue"
            | "cgquest"
            | "cgskill"
            | "cgtable"
    )
}

#[derive(Default)]
pub(super) struct Pending {
    pub paused: bool,
    files: BTreeSet<PathBuf>,
    task: Option<gpui::Task<()>>,
}

impl Pending {
    pub fn reset(&mut self) {
        self.files.clear();
        self.task = None;
    }
}

impl Studio {
    pub(super) fn queue_linked_assets(&mut self, event: &mut Value, cx: &mut Context<Self>) {
        if event["root"].as_str().map(Path::new) != Some(self.doc.project_root.as_path()) {
            return;
        }
        let Ok(paths) = serde_json::from_value::<Vec<PathBuf>>(event["paths"].take()) else {
            return;
        };
        self.session.thumbnails.changed(&paths);
        self.session.models.changed(&paths);
        if event["structural"] == true {
            let mut selected = self
                .selected_file()
                .map(|entry| entry.path.clone())
                .or_else(|| self.session.assets.tree.restore_selection.take());
            if let Ok(moves) = serde_json::from_value::<Vec<[PathBuf; 2]>>(event["renames"].take())
                && !moves.is_empty()
            {
                self.viewport.post(
                    json!({"op":"trackRenames","root":self.doc.project_root,"renames":moves}),
                );
                for [old, new] in moves {
                    self.doc.remap_model_sources(&old, &new);
                    let a = &mut self.session.assets;
                    a.shortcuts.relocated(&old, &new);
                    if let Ok(relative) = a.folder.strip_prefix(&old) {
                        a.folder = new.join(relative);
                    }
                    if let Some(path) = selected.as_mut()
                        && let Ok(relative) = path.strip_prefix(&old)
                    {
                        *path = if relative.as_os_str().is_empty() { new.clone() } else { new.join(relative) };
                    }
                }
            }
            let a = &mut self.session.assets;
            a.refresh_changed(&paths);
            if a.filter.is_empty() {
                self.session.selected_asset =
                    selected.and_then(|path| a.files.iter().position(|entry| entry.path == path));
            } else {
                a.tree.restore_selection = selected;
                self.session.selected_asset = None;
            }
        }
        cx.notify();
        // The protocol probes isolate the watcher round trip from their manual writes.
        if self.session.links.paused
            || self.check.as_ref().is_some_and(|t| t.stage != 131)
            || self.benchmark.is_some()
        {
            return;
        }
        let links = &mut self.session.links;
        links
            .files
            .extend(paths.into_iter().filter(|path| supported(path) || model_dependency(path)));
        if links.files.is_empty() {
            return;
        }
        links.task = Some(cx.spawn(async move |this, cx| {
            loop {
                cx.background_executor().timer(Duration::from_millis(180)).await;
                let waiting = this.update(cx, |studio, _| {
                    let s = &mut studio.session;
                    if studio.disconnected || s.links.paused { return false; }
                    // Do not split one undoable gesture into two or replace a
                    // component while a field editor still points at its index.
                    if studio.loading || studio.saving || s.busy || s.playing || s.placing_asset
                        || s.gesture.is_some() || s.slider.is_some() || s.color_dialog || studio.scrub.is_some()
                        || s.world.drawing() || s.world.draft() || s.world.tracking() || !s.tiles.points.is_empty()
                        || studio.entry.is_some() || s.text.is_some() || studio.drag.is_some() {
                        return true;
                    }
                    let paths = std::mem::take(&mut s.links.files);
                    studio.viewport.post(json!({"op":"refreshLinks","root":studio.doc.project_root,"paths":paths}));
                    false
                }).unwrap_or(false);
                if !waiting { break; }
            }
        }));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_data_edits_are_automatic() {
        assert!(model_dependency(Path::new("forest.BIN")));
        assert!(model_dependency(Path::new("texture.jpg")));
        assert!(!supported(Path::new("forest.bin")));
        for path in [
            "Linen.CGMI",
            "dust.cgfx",
            "move.cgstate",
            "blue.cgbp",
            "demo.cganim",
            "arch.GLB",
            "rock.obj",
            "tree.gltf",
            "tree.FBX",
        ] {
            assert!(supported(Path::new(path)));
        }
        for path in [
            "level.cgs",
            "tree.prefab",
            "Mountain.cgworld",
            "walk.cgstate.meta",
            "script.cs",
        ] {
            assert!(!supported(Path::new(path)));
        }
    }
}
