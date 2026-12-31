use super::*;
use windows_sys::Win32::Foundation::HWND;

pub enum Item {
    Command(String, Action),
    Checked(String, Action),
    Disabled(String),
    Group(&'static str, Vec<Item>),
    Separator,
}
pub fn command(label: &str, action: Action) -> Item {
    Item::Command(label.to_owned(), action)
}

pub fn build_menu(items: &[Item], actions: &mut Vec<Action>) -> Option<HMENU> {
    // SAFETY: AppendMenuW copies each title. On success the parent owns its
    // submenus. Only leaf commands consume the one-based IDs returned by Win32.
    unsafe {
        let menu = CreatePopupMenu();
        if menu.is_null() {
            return None;
        }
        for item in items {
            let (flags, id, label) = match item {
                Item::Command(label, action) | Item::Checked(label, action) => {
                    actions.push(*action);
                    let flag = if matches!(item, Item::Checked(..)) {
                        MF_CHECKED
                    } else {
                        0
                    };
                    (MF_STRING | flag, actions.len(), label.as_str())
                }
                Item::Disabled(label) => (MF_STRING | MF_GRAYED, 0, label.as_str()),
                Item::Group(name, children) => {
                    let Some(submenu) = build_menu(children, actions) else {
                        DestroyMenu(menu);
                        return None;
                    };
                    (MF_POPUP, submenu as usize, *name)
                }
                Item::Separator => (MF_SEPARATOR, 0, ""),
            };
            let text = label.encode_utf16().chain(Some(0)).collect::<Vec<_>>();
            if AppendMenuW(menu, flags, id, text.as_ptr()) == 0 {
                if flags == MF_POPUP {
                    DestroyMenu(id as HMENU);
                }
                DestroyMenu(menu);
                return None;
            }
        }
        Some(menu)
    }
}

pub fn choose_at(owner: HWND, items: &[Item], anchor: Option<(i32, i32)>) -> Option<Action> {
    let mut actions = Vec::new();
    let menu = build_menu(items, &mut actions)?;
    // SAFETY: this fresh popup is consumed by track_menu.
    let index = unsafe { commands::track_menu(menu, owner, anchor) }?;
    actions.get(index).copied()
}

#[cfg(test)]
#[test]
fn menu_state_does_not_shift_dialog_commands() {
    use commands::DialogPage;
    let items = [
        Item::Disabled("撤销".into()),
        Item::Checked("启用吸附".into(), Action::Snap),
        Item::Separator,
        command("项目设置…", Action::Dialog(DialogPage::Project)),
        command("首选项…", Action::Dialog(DialogPage::Preferences)),
    ];
    let mut actions = Vec::new();
    let menu = build_menu(&items, &mut actions).unwrap();
    // SAFETY: the test owns this menu for the duration of the queries.
    unsafe {
        assert_ne!(GetMenuState(menu, 0, MF_BYPOSITION) & MF_GRAYED, 0);
        assert_ne!(GetMenuState(menu, 1, MF_BYPOSITION) & MF_CHECKED, 0);
        assert_eq!(GetMenuItemID(menu, 3), 2);
        assert_eq!(GetMenuItemID(menu, 4), 3);
        DestroyMenu(menu);
    }
    assert!(matches!(
        actions.as_slice(),
        [
            Action::Snap,
            Action::Dialog(DialogPage::Project),
            Action::Dialog(DialogPage::Preferences)
        ]
    ));
}
