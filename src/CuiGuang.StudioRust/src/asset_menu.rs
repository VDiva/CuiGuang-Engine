use super::*;
use project::NewAsset;
use std::path::Path;

#[cfg(test)]
use native_menu::build_menu;
use native_menu::{Item, command};

// Drag-and-drop and the context menu must agree on the bridge operation.
pub fn apply_op(path: &Path) -> Option<&'static str> {
    Some(match path.extension()?.to_str()?.to_ascii_lowercase().as_str() {
        "prefab" => "instantiate",
        "cgmat" | "cgmi" => "material",
        "cgfx" => "effect",
        "cg2d" => "stage2d",
        "cgvolume" | "cgclip" | "cgstate" | "cganim" | "cgrig2d" | "cgbp" | "cgtimeline" | "cgui" | "cgworld"
        | "cgbt" | "cgbb" | "cgdialogue" | "cgquest" | "cgskill" | "cgtable" => "applyAsset",
        "cs" => "attachScript",
        "obj" | "glb" | "gltf" | "fbx" | "cgmodel" => "import",
        _ => return None,
    })
}

pub fn apply_label(path: &Path) -> Option<&'static str> {
    match apply_op(path)? {
        "attachScript" => Some("挂载到选中对象"),
        "import" | "instantiate" => None,
        _ => Some("应用到选中对象"),
    }
}

pub fn viewport_asset(path: &Path) -> bool {
    matches!(apply_op(path), Some("import" | "instantiate" | "material"))
}

pub fn viewport_point(bounds: Bounds<Pixels>, point: Point<Pixels>) -> Option<[f32; 2]> {
    if bounds.size.width <= px(0.) || bounds.size.height <= px(0.) || !bounds.contains(&point) {
        return None;
    }
    let offset = point - bounds.origin;
    Some([offset.x / bounds.size.width, offset.y / bounds.size.height])
}

impl Studio {
    pub fn cancel_placement(&mut self) {
        if std::mem::take(&mut self.session.placing_asset) {
            self.viewport.post(json!({"op":"cancelPlacement"}));
        }
    }

    pub fn place_asset(&mut self, path: &Path, point: Point<Pixels>, ctrl: bool, commit: bool) {
        self.place_part(path, None, point, ctrl, commit);
    }

    pub fn place_part(&mut self, path: &Path, part: Option<&model_inspector::Part>, point: Point<Pixels>, ctrl: bool, commit: bool) {
        let Some([x, y]) = viewport_point(self.viewport.bounds.get(), point).filter(|_| {
            self.has_frame && !self.loading && !self.saving && !self.session.busy
                && !self.session.game && !self.session.playing && self.benchmark.is_none()
                && !self.viewport.over_preview(point) && viewport_asset(path)
        }) else {
            self.cancel_placement();
            return;
        };
        let step = self.snap_steps(ctrl)[0];
        let op = if commit { "placeAsset" } else { "previewPlacement" };
        let message = json!({"op":op, "path":path, "part":part, "x":x, "y":y, "snap":step});
        self.session.placing_asset = !commit;
        if commit {
            self.session.selected_asset = None;
            self.request(message);
        } else {
            self.viewport.post(message);
        }
    }
}

pub fn items(target: Option<&Path>) -> Vec<Item> {
    use Action::*;
    use Item::*;
    let mut items = Vec::new();
    if let Some(path) = target {
        let open = match project::resource_extension(path) {
            Some(".prefab") => "编辑预制体",
            Some(".cgmat" | ".cgmi") => "编辑材质",
            Some(".cgfx") => "编辑特效",
            Some(".cgrig2d") => "编辑 2D 骨骼角色",
            _ if model_studio::supported(path) && !path.is_dir() => "在模型工作台中打开",
            _ if path
                .extension()
                .is_some_and(|e| e.eq_ignore_ascii_case("cs")) =>
            {
                "在 C# 工程中打开"
            }
            _ => "打开",
        };
        items.push(command(open, OpenAsset));
        if apply_op(path) == Some("instantiate") {
            items.push(command("实例化到场景", ApplyAsset));
        }
        if apply_op(path) == Some("import") && !path.is_dir() {
            items.push(command("添加到场景", ApplyAsset));
        }
        items.push(command("引用关系图…", ReferenceGraph));
        if links::supported(path) {
            items.push(command("更新场景中的关联对象", SyncLinked));
        }
        if let Some(label) = apply_label(path) {
            items.push(command(label, ApplyAsset));
        }
        if project::resource_extension(path) == Some(".cgmat") {
            items.push(command("从此材质创建实例…", MaterialInstance));
        }
        items.push(command("复制路径", CopyAssetPath));
        items.push(Separator);
    }
    items.push(command("新建文件夹…", CreateAsset(NewAsset::Folder)));
    items.push(command("新建 FBX 模型…\t.fbx", CreateAsset(NewAsset::Fbx)));
    items.push(command("C# 组件脚本…", CreateAsset(NewAsset::Script)));
    let mut groups: Vec<(&str, Vec<Item>)> = Vec::new();
    for &(ext, label, group) in project::RESOURCES {
        let entry = command(
            &format!("{label}…\t{ext}"),
            CreateAsset(NewAsset::Resource(ext)),
        );
        if group == "基础" {
            items.push(entry);
            if ext == ".prefab" {
                items.push(command(
                    "UI 预制体…\t.prefab",
                    CreateAsset(NewAsset::UiPrefab),
                ));
            }
        } else if let Some((_, children)) = groups.iter_mut().find(|(name, _)| *name == group) {
            children.push(entry);
        } else {
            groups.push((group, vec![entry]));
        }
    }
    items.push(Separator);
    items.extend(
        groups
            .into_iter()
            .map(|(label, children)| Group(label, children)),
    );
    items.push(command(
        "脚本配置…\tDataAsset",
        CreateAsset(NewAsset::Config),
    ));
    items.push(Group(
        "选中对象",
        vec![
            command("创建 C# 脚本并挂载…", CreateAsset(NewAsset::ScriptAttach)),
            command("保存为预制体…", CreateAsset(NewAsset::Prefab)),
            command("生成 UI 绑定脚本…", CreateAsset(NewAsset::Bindings)),
        ],
    ));
    items.push(Separator);
    items.push(command("导入模型…", Import));
    items.push(command("打开 C# 工程", CodeProject));
    items.push(command("在资源管理器中定位", RevealAsset));
    items
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn model_studio_is_independent_from_scene_import() {
        for ext in ["GLB", "glTf", "oBj", "FBX", "cgmodel", "cgmat", "cs", "png"] {
            let file = PathBuf::from(format!("模型 文件.{ext}"));
            let entries = items(Some(&file));
            assert_eq!(
                matches!(entries.first(), Some(Item::Command(label, Action::OpenAsset)) if label == "在模型工作台中打开"),
                matches!(ext, "GLB" | "glTf" | "oBj" | "FBX" | "cgmodel")
            );
            let placeable = matches!(ext, "GLB" | "glTf" | "oBj" | "FBX" | "cgmodel");
            assert_eq!(apply_op(&file) == Some("import"), placeable);
            assert_eq!(
                entries.iter().any(|item| matches!(item,
                    Item::Command(label, Action::ApplyAsset) if label == "添加到场景")),
                placeable
            );
        }
    }

    #[test]
    fn viewport_drops_use_logical_scene_bounds_and_only_place_supported_assets() {
        for ext in ["GLB", "gltf", "obj", "FbX", "Prefab", "cgmat", "CGMI"] {
            assert!(viewport_asset(Path::new(&format!("模型.{ext}"))));
        }
        for ext in ["cs", "cgs", "cgclip", "txt", "cgfx"] {
            assert!(!viewport_asset(Path::new(&format!("文件.{ext}"))));
        }
        let bounds = Bounds {
            origin: gpui::point(px(220.), px(112.)),
            size: size(px(800.), px(360.)),
        };
        let at = |x, y| viewport_point(bounds, gpui::point(px(x), px(y)));
        assert_eq!(at(420., 382.), Some([0.25, 0.75]));
        assert_eq!(at(150., 382.), None);
        assert_eq!(at(420., 473.), None);
        assert_eq!(viewport_point(Bounds::default(), Point::default()), None);
    }

    #[test]
    fn creative_assets_apply_from_menu_and_drop_with_the_same_operation() {
        for ext in [
            ".cgvolume", ".cgclip", ".cgstate", ".cganim", ".cgrig2d", ".cgbp", ".cgtimeline", ".cgui", ".cgworld",
            ".cgbt", ".cgbb", ".cgdialogue", ".cgquest", ".cgskill", ".cgtable",
        ] {
            let path = PathBuf::from(format!("示例 文件{}", ext.to_ascii_uppercase()));
            assert_eq!(project::resource_extension(&path), Some(ext));
            assert_eq!(apply_op(&path), Some("applyAsset"));
            let list = items(Some(&path));
            assert_eq!(list.iter().filter(|item| matches!(item,
                Item::Command(label, Action::ApplyAsset) if label == "应用到选中对象"
            )).count(), 1, "{ext}");
        }
        for (file, op) in [
            ("实例.prefab", Some("instantiate")), ("模型.glb", Some("import")),
            ("模板.cgs", None), ("笔记.txt", None),
        ] {
            let path = Path::new(file);
            assert_eq!(apply_op(path), op);
            assert_eq!(apply_label(path), None);
        }
    }

    #[test]
    fn prefab_edit_and_placement_are_separate() {
        let menu = items(Some(Path::new("设置窗口.prefab")));
        assert!(matches!(menu[0], Item::Command(_, Action::OpenAsset)));
        assert!(matches!(menu[1], Item::Command(_, Action::ApplyAsset)));
    }

    #[test]
    fn creation_and_context_popups_expose_the_catalog() {
        for path in [
            None,
            Some(Path::new("脚本.CS")),
            Some(Path::new("瓷器.cgmat")),
            Some(Path::new("火花.cgfx")),
            Some(Path::new("星灯.cg2d")),
        ] {
            let list = items(path);
            let mut actions = Vec::new();
            let menu = build_menu(&list, &mut actions).unwrap();
            unsafe {
                assert_eq!(GetMenuItemCount(menu) as usize, list.len());
                for (i, item) in list.iter().enumerate() {
                    if let Item::Group(_, children) = item {
                        assert_eq!(
                            GetMenuItemCount(GetSubMenu(menu, i as i32)) as usize,
                            children.len()
                        );
                    }
                }
                DestroyMenu(menu);
            }
            for &(ext, _, _) in project::RESOURCES {
                assert_eq!(
                    actions
                        .iter()
                        .filter(
                            |a| matches!(a, Action::CreateAsset(NewAsset::Resource(e)) if *e == ext)
                        )
                        .count(),
                    1,
                    "{ext}"
                );
            }
            assert!(list.iter().any(|i| matches!(
                i,
                Item::Command(_, Action::CreateAsset(NewAsset::Resource(".cgmat")))
            )));
            assert!(list.iter().any(|i| matches!(
                i,
                Item::Command(label, Action::CreateAsset(NewAsset::UiPrefab)) if label == "UI 预制体…\t.prefab"
            )));
            assert!(list.iter().any(|i| matches!(
                i,
                Item::Command(label, Action::CreateAsset(NewAsset::Fbx)) if label == "新建 FBX 模型…\t.fbx"
            )));
            assert_eq!(
                actions
                    .iter()
                    .any(|a| matches!(a, Action::MaterialInstance)),
                path == Some(Path::new("瓷器.cgmat"))
            );
            assert_eq!(
                actions.iter().any(|a| matches!(a, Action::ApplyAsset)),
                path.is_some()
            );
            if path.is_some() {
                assert!(matches!(actions[0], Action::OpenAsset));
            }
        }
    }
}
