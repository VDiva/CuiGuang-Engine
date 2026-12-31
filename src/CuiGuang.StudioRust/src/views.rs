use super::*;

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Command {
    Quad, Pin, Preview, Dismiss, Show, Reset, Swap(usize), Set(usize), Go(usize), Clear(usize),
}

#[derive(Default, serde::Deserialize)]
pub(crate) struct Info {
    pub names: [String; 4],
    pub camera: Option<String>,
    pub marks:u16,
    pub pinned: bool,
    pub preview: bool,
    #[serde(default)]
    pub fov: f32,
    #[serde(default, rename = "canRestore")]
    pub can_restore: bool,
}

#[derive(Default)]
pub(crate) struct State {
    pub quad: bool,
    pub ready:u64,
    pub failed:bool,
    pub dismissed:bool,
    pub info: Info,
}

impl State {
    pub(crate) fn on_selection(&mut self) {
        // A new selection can also retry a failed surface without changing
        // the user's automatic preview preference or a pinned camera.
        self.dismissed = false;
        self.failed = false;
    }
}

pub(crate) fn shortcut(k:&str, ctrl:bool, alt:bool) -> Option<Command> {
    if alt {
        return match (ctrl,k) {
            (false,"4")=>Some(Command::Quad),
            (false,"p")=>Some(Command::Pin),
            _=>None,
        };
    }
    if k.len()!=1 { return None; }
    let i=k.parse::<usize>().ok()?;
    Some(if ctrl {Command::Set(i)} else {Command::Go(i)})
}

impl Session {
    pub(crate) fn can_preview_camera(&self)->bool {
        !self.playing && !self.game && self.world.mode.is_none()
    }

    pub(crate) fn can_edit_views(&self)->bool {
        self.can_preview_camera() && self.before_2d.is_none()
    }

    pub(crate) fn allows_view_command(&self, command: Command) -> bool {
        match command {
            Command::Pin | Command::Preview | Command::Dismiss | Command::Show => self.can_preview_camera(),
            _ => self.can_edit_views(),
        }
    }
}

impl Studio {
    pub(crate) fn view_menu(&self) -> Vec<native_menu::Item> {
        use native_menu::Item;
        let info=&self.session.views.info;
        let toggle=|title:&str,command,active:bool| {
            if active {Item::Checked(title.into(),Action::EditView(command))}
            else {Item::Command(title.into(),Action::EditView(command))}
        };
        let mut entries=vec![Item::Separator];
        if self.session.can_edit_views() {
            entries.push(toggle("四视图\tAlt+4",Command::Quad,self.session.views.quad));
            if self.session.views.quad {
                entries.push(toggle("将顶、前、右视图对准所选对象",Command::Reset,false));
            }
        }
        entries.push(toggle("选中摄像机时显示画中画",Command::Preview,info.preview&&!self.session.views.failed));
        entries.push(if info.camera.is_some() {
            toggle("固定摄像机预览\tAlt+P",Command::Pin,info.pinned)
        }else {Item::Disabled("固定摄像机预览（请先选中摄像机）".into())});
        if !self.session.can_edit_views() {return entries;}
        let mut recall=vec![];
        let mut store=vec![];
        let mut clear=vec![];
        for i in (1..10).chain([0]) {
            let valid=info.marks&(1<<i)!=0;
            let label=format!("视角 {i}\t{i}");
            recall.push(if valid {Item::Command(label,Action::EditView(Command::Go(i)))}
                        else {Item::Disabled(format!("视角 {i}  ·  空"))});
            store.push(Item::Command(format!("{}视角 {i}\tCtrl+{i}",if valid {"覆盖"} else {"保存"}),Action::EditView(Command::Set(i))));
            if valid {clear.push(Item::Command(format!("移除视角 {i}"),Action::EditView(Command::Clear(i))));}
        }
        entries.push(Item::Group("跳到视角书签",recall));
        entries.push(Item::Group("保存视角书签",store));
        if !clear.is_empty(){entries.push(Item::Group("移除视角书签",clear));}
        entries
    }

    pub(crate) fn edit_view(&mut self,command:Command) {
        if !self.session.allows_view_command(command) || self.session.gesture.is_some() || self.looking() {return;}
        let state=&mut self.session.views;
        let (action,slot)=match command {
            Command::Quad=>{
                state.quad=!state.quad;
                state.failed=false;
                self.status=if state.quad {"四视图   ·   单击选择，滚轮缩放，双击辅助视图交换到主视口"}
                    else {"单视图   ·   Alt+4 切换四视图"}.into();
                if !state.quad{return;}
                ("reset",0)
            }
            Command::Pin=>{
                if state.info.camera.is_none(){self.error("请先选中一个摄像机。");return;}
                state.dismissed=false;
                if !state.info.pinned {state.quad=false;state.failed=false;}
                ("pin",0)
            }
            Command::Preview | Command::Show=>{
                state.dismissed=false;
                let restore=state.failed || command==Command::Show;
                state.failed=false;
                if restore && state.info.preview {return;}
                ("preview",0)
            }
            Command::Dismiss=>{
                // Closing the inset is temporary. Only the menu changes auto-preview.
                state.dismissed=true;
                if !state.info.pinned {return;}
                ("pin",0)
            }
            Command::Reset=>("reset",0),
            Command::Swap(i)=>{
                self.session.handles.clear();
                self.session.ui_rect=None;
                ("swap",i)
            }
            Command::Set(i)=>{
                self.status=format!("已保存视角 {i}   ·   按 {i} 返回{}",if self.doc.path.as_os_str().is_empty() {"   ·   未保存场景仅本次有效"} else {""});
                ("set",i)
            }
            Command::Go(i)=>{
                if state.info.marks&(1<<i)==0 {
                    self.status=format!("视角 {i} 为空，按 Ctrl+{i} 保存当前视角。");
                    return;
                }
                self.session.handles.clear();
                self.session.ui_rect=None;
                self.status=format!("已跳到视角 {i}");
                ("go",i)
            }
            Command::Clear(i)=>{
                self.status=format!("已移除视角 {i}");
                ("clear",i)
            }
        };
        self.viewport.post(json!({"op":"editView","action":action,"slot":slot}));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn selection_resets_only_temporary_preview_state() {
        let mut state=State { dismissed:true, failed:true, ..Default::default() };
        state.on_selection();
        assert!(!state.dismissed && !state.failed && !state.info.preview);
        state.info.preview=true;
        state.info.pinned=true;
        state.on_selection();
        assert!(state.info.preview && state.info.pinned);
    }

    #[test]
    fn plane_view_keeps_camera_preview_without_switching_the_editor_projection() {
        let mut session=Session { before_2d: Some((false,false)), ..Default::default() };
        assert!(session.can_preview_camera());
        assert!(session.allows_view_command(Command::Pin));
        assert!(session.allows_view_command(Command::Preview));
        assert!(!session.allows_view_command(Command::Quad));
        assert!(!session.allows_view_command(Command::Go(1)));
        session.game=true;
        assert!(!session.can_preview_camera());
        session.game=false;
        session.playing=true;
        assert!(!session.can_preview_camera());
    }

    #[test]
    fn view_shortcuts_keep_project_and_play_commands_distinct() {
        assert_eq!(shortcut("4",false,true),Some(Command::Quad));
        assert_eq!(shortcut("4",true,false),Some(Command::Set(4)));
        assert_eq!(shortcut("4",false,false),Some(Command::Go(4)));
        assert_eq!(shortcut("p",true,true),None);
        assert_eq!(shortcut("p",false,true),Some(Command::Pin));
        assert_eq!(shortcut("p",true,false),None);
    }
}
