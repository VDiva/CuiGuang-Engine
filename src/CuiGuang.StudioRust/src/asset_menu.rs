use super::*;
use project::NewAsset;
use std::path::Path;

#[cfg(test)]
use native_menu::build_menu;
use native_menu::{Item, command};

pub fn apply_label(path: &Path) -> Option<&'static str> {
    if path.extension()?.eq_ignore_ascii_case("cs") {
        Some("挂载到选中对象")
    } else if matches!(
        project::resource_extension(path),
        Some(".cgmat" | ".cgmi" | ".cgfx")
    ) {
        Some("应用到选中对象")
    } else {
        None
    }
}

pub fn items(target: Option<&Path>) -> Vec<Item> {
    use Action::*;
    use Item::*;
    let mut items = Vec::new();
    if let Some(path) = target {
        let open = match project::resource_extension(path) {
            Some(".prefab") => "实例化到场景",
            Some(".cgmat" | ".cgmi") => "编辑材质",
            Some(".cgfx") => "编辑特效",
            _ if path
                .extension()
                .is_some_and(|e| e.eq_ignore_ascii_case("cs")) =>
            {
                "在 C# 工程中打开"
            }
            _ => "打开",
        };
        items.push(command(open, OpenAsset));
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
    items.push(command("C# 组件脚本…", CreateAsset(NewAsset::Script)));
    let mut groups: Vec<(&str, Vec<Item>)> = Vec::new();
    for &(ext, label, group) in project::RESOURCES {
        let entry = command(
            &format!("{label}…\t{ext}"),
            CreateAsset(NewAsset::Resource(ext)),
        );
        if group == "基础" {
            items.push(entry);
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
        "脚本配置…\tScriptableObject",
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
    fn creation_and_context_popups_expose_the_catalog() {
        for path in [
            None,
            Some(Path::new("脚本.CS")),
            Some(Path::new("瓷器.cgmat")),
            Some(Path::new("火花.cgfx")),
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
