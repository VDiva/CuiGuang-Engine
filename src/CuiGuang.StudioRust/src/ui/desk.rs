use super::*;
use crate::team::{self, Panel};
use std::collections::BTreeMap;
use std::path::Path;

type Snapshot = BTreeMap<String, String>;

fn values(doc: &Document) -> (String, Snapshot) {
    let Some(node) = doc.nodes.get(doc.id) else { return ("未选择对象".into(), Snapshot::new()); };
    let mut rows = Snapshot::new();
    rows.insert("对象 / 启用".into(), if node.state.enabled {"是"}else{"否"}.into());
    rows.insert("对象 / 层".into(),doc.layer_name(node.layer).unwrap_or("未命名").into());
    for (i,key) in ["位置","旋转","缩放"].iter().enumerate() {
        let v=&node.state.values[3*i..3*i+3];
        rows.insert(format!("变换 / {key}"),format!("{:.3}   {:.3}   {:.3}",v[0],v[1],v[2]));
    }
    let mut seen = BTreeMap::new();
    for (index,group) in node.properties.iter().enumerate() {
        let kind = node.components.get(index).map(String::as_str).unwrap_or(&group.name);
        let count = seen.entry(kind).or_insert(0);
        *count+=1;
        let prefix=if *count==1 {kind.to_owned()} else {format!("{kind} ({count})")};
        for field in &group.fields {
            let text=field.value.as_str().map(str::to_owned).unwrap_or_else(||field.value.to_string());
            rows.insert(format!("{prefix} / {}",field.name),text);
        }
    }
    (node.name.clone(), rows)
}

#[derive(Default)]
struct Index {
    scenes: Vec<PathBuf>,
    changes: Vec<team::Change>,
    detail: Option<(usize,String)>,
    status: String,
    request: u64,
}

struct Desk {
    owner: gpui::WeakEntity<Studio>,
    kind: Panel,
    root: PathBuf,
    pinned: (String, Snapshot),
    only_changed: bool,
    index: Index,
}

impl Studio {
    pub(crate) fn float_panel(&mut self, kind: Panel, cx:&mut Context<Self>) {
        let owner=cx.entity();
        let root=self.doc.project_root.clone();
        for handle in cx.windows().into_iter().filter_map(|w| w.downcast::<Desk>()) {
            if handle.read(cx).is_ok_and(|v|v.kind==kind && v.owner==owner.downgrade() && v.root==root) {
                let _=handle.update(cx, |d,w,cx|{ w.activate_window(); d.refresh(cx); });
                return;
            }
        }
        let pinned=if kind==Panel::Compare {values(&self.doc)}else{Default::default()};
        let width=if kind==Panel::Compare || kind==Panel::Changes {800.}else{620.};
        let bounds=Bounds::centered(None,size(px(width),px(580.)),cx);
        cx.open_window(WindowOptions{
            window_bounds:Some(WindowBounds::Windowed(bounds)),
            window_min_size:Some(size(px(450.),px(300.))),
            titlebar:Some(TitlebarOptions{title:Some(format!("淬光 Studio   /   {}",kind.title()).into()),..Default::default()}),
            ..Default::default()
        },move |w,cx| cx.new(|cx:&mut Context<Desk>|{
            cx.observe_release_in(&owner,w, |_,_,w,_| w.remove_window()).detach();
            cx.observe(&owner,|_,_,cx|cx.notify()).detach();
            cx.observe_window_activation(w, |_,_,cx|cx.notify()).detach();
            let mut panel=Desk { owner:owner.downgrade(),kind,root,pinned,only_changed:false,index:Index::default() };
            panel.refresh(cx);
            panel
        })).detach_and_log_err(cx);
    }
}

fn tool(id:&'static str,caption:&str,active:bool)->gpui::Stateful<Div>{
    row().id(id).h(px(26.)).flex_none().px_2().rounded(px(4.)).cursor_pointer()
        .bg(rgb(if active { CURRENT } else { HEAD })).hover(|b|b.bg(rgb(HOVER))).child(label(caption,TEXT))
}

fn cell(id: &'static str, text:&str, tone:u32) -> Div {
    let hint=text.to_owned();
    div().flex_1().min_w_0().px_2().child(label(text,tone).id(id).truncate()
        .tooltip(move |_,cx|cx.new(|_|FieldHint(hint.clone())).into()))
}

impl Desk {
    fn refresh(&mut self, cx:&mut Context<Self>){
        let kind=self.kind;
        if !matches!(kind,Panel::Scenes|Panel::Changes) { cx.notify(); return; }
        self.index.request+=1;
        let job=self.index.request;
        self.index.status="正在读取…".into();
        self.index.detail=None;
        let path=self.root.clone();
        cx.spawn(async move |this,cx|{
            let result=cx.background_executor().spawn(async move {
                match kind {
                    Panel::Scenes=>team::scene_files(&path).map(|s|(s,vec![])),
                    _=>team::status(&path).map(|c|(vec![],c)),
                }
            }).await;
            let _=this.update(cx,|d,cx|{
                if job!=d.index.request{return;}
                match result {
                    Ok((scenes,changes))=>{
                        d.index.status=if kind==Panel::Scenes {format!("{} 个场景  ·  在独立窗口编辑，分别保存",scenes.len())}
                            else {format!("{} 项更改   /   {} 个冲突   ·   只读",changes.len(),changes.iter().filter(|c|c.conflict()).count())};
                        d.index.scenes=scenes;
                        d.index.changes=changes;
                    }
                    Err(e)=>{d.index.status=e; d.index.scenes.clear(); d.index.changes.clear();}
                }
                cx.notify();
            });
        }).detach();
        cx.notify();
    }

    fn show_diff(&mut self, i:usize, history:bool, cx:&mut Context<Self>){
        let Some(change)=self.index.changes.get(i).cloned() else{return;};
        self.index.request+=1;
        let job=self.index.request;
        let root=self.root.clone();
        self.index.detail=Some((i,"读取中…".into()));
        cx.spawn(async move |this,cx|{
            let content=cx.background_executor().spawn(async move{ team::inspect(&root,&change,history) }).await;
            let _=this.update(cx,|d,cx|{
                if job==d.index.request {
                    d.index.detail=Some((i,content.unwrap_or_else(|e|e)));
                    cx.notify();
                }
            });
        }).detach();
        cx.notify();
    }
    fn open_scene(&self, path:&Path, cx:&mut Context<Self>){
        let Some(owner)=self.owner.upgrade() else{return;};
        let doc=&owner.read(cx).doc;
        if doc.project_root!=self.root {return;}
        for handle in cx.windows().into_iter().filter_map(|h|h.downcast::<Studio>()) {
            if handle.read(cx).is_ok_and(|s|s.doc.path==path) {
                let _=handle.update(cx, |_,w,_| w.activate_window());
                return;
            }
        }
        let (entry,scene)=if doc.project_explicit {
            (doc.project_file.clone(),Some(path.to_owned()))
        }else{(path.to_owned(),None)};
        open_scene_window(cx,entry.to_string_lossy().into_owned(),None,None,scene).detach_and_log_err(cx);
    }
    fn overview(&self, mut top:Div, cx:&mut Context<Self>)->Div{
        top=top.child(tool("reload","刷新",false).on_click(cx.listener(|d,_,_,cx|d.refresh(cx))));
        let mut rows=column().flex_1().min_h_0().id("project-rows").overflow_y_scroll();
        if self.kind==Panel::Scenes {
            let active: BTreeMap<_,_> =cx.windows().into_iter().filter_map(|h|h.downcast::<Studio>())
                .filter_map(|h|{let s=h.read(cx).ok()?; Some((s.doc.path.clone(),(s.doc.dirty(),s.doc.nodes.len()))) }).collect();
            for (i,path) in self.index.scenes.iter().enumerate(){
                let state=active.get(path);
                let caption=match state {
                    Some((true,n))=>format!("{n} 个对象 · 未保存"),
                    Some((false,n))=>format!("{n} 个对象 · 已打开"),
                    None=>"打开".into(),
                };
                let target=path.clone();
                rows=rows.child(row().id(("open-scene",i)).cursor_pointer().flex_none().h(px(36.)).px_3().gap_2()
                    .hover(|b|b.bg(rgb(HOVER))).child(icon("scene",GOLD,16.))
                    .child(label(relative(&self.root,path),TEXT).truncate().flex_1())
                    .child(label(caption,if state.is_some_and(|s|s.0){GOLD}else{BLUE}))
                    .on_click(cx.listener(move|d,_,_,cx|d.open_scene(&target,cx))));
            }
        }else{
            for (i,change) in self.index.changes.iter().enumerate(){
                let path=change.path.clone();
                let selected=self.index.detail.as_ref().is_some_and(|(index,_)| *index==i);
                rows=rows.child(row().id(("file",i)).flex_none().h(px(32.)).px_2().gap_2()
                    .when(selected,|r|r.bg(rgb(CURRENT))).hover(|b|b.bg(rgb(HEAD)))
                    .child(label(format!("{}  {}",change.state,change.label()),if change.conflict(){RED}else{GOLD}).w(px(91.)))
                    .child(label(relative(&self.root,&path),TEXT).truncate().flex_1())
                    .child(tool("diff","差异",false).on_click(cx.listener(move|d,_,_,cx|d.show_diff(i,false,cx))))
                    .child(tool("history","历史",false).on_click(cx.listener(move|d,_,_,cx|d.show_diff(i,true,cx))))
                    .child(tool("reveal","定位",false).on_click(move|_,_,cx|cx.reveal_path(&path))));
            }
        }
        let mut page=column().size_full().child(top)
            .child(label(&self.index.status,SOFT).bg(rgb(HEAD)).px_3().py_1().truncate().flex_none()).child(rows);
        if let Some((i,text))=&self.index.detail {
            let copy=text.clone();
            page=page.child(row().h(px(36.)).px_2().gap_2().bg(rgb(BLACK)).flex_none()
                .child(label(relative(&self.root,&self.index.changes[*i].path),BLUE).flex_1().truncate())
                .child(tool("copy","复制",false).on_click(move|_,_,cx|cx.write_to_clipboard(gpui::ClipboardItem::new_string(copy.clone()))))
                .child(tool("dismiss","收起",false).on_click(cx.listener(|d,_,_,cx|{d.index.request+=1;d.index.detail=None;cx.notify();}))));
            let mut panel=column().flex_1().min_h_0().id(("git-details",self.index.request as usize))
                .px_2().overflow_scroll().font_family("Consolas");
            for line in text.lines().take(900){
                let tone=match line.chars().next(){Some('+')=>GREEN,Some('-')=>RED,Some('@')=>BLUE,_=>TEXT};
                panel=panel.child(label(line.chars().take(1024).collect::<String>(),tone).flex_none());
            }
            page=page.child(panel);
        }
        page
    }

    fn compare(&self, mut top:Div, current:(String,Snapshot), cx:&mut Context<Self>)->Div{
        top=top.child(tool("pin","以当前为基准",false).on_click(cx.listener(|d,_,_,cx|{
            if let Some(owner)=d.owner.upgrade(){d.pinned=values(&owner.read(cx).doc);}
            cx.notify();
        }))).child(tool("changes","仅差异",self.only_changed).on_click(cx.listener(|d,_,_,cx|{d.only_changed=!d.only_changed;cx.notify();})));
        let mut rows=column().flex_1().min_h_0().id("compare").overflow_y_scroll();
        let keys:std::collections::BTreeSet<_>=self.pinned.1.keys().chain(current.1.keys()).collect();
        let mut total=0;
        let mut diff=0;
        for (i,key) in keys.into_iter().enumerate() {
            let before=self.pinned.1.get(key);
            let after=current.1.get(key);
            let changed=before!=after;
            if changed{diff+=1;}
            if !changed && self.only_changed {continue;}
            total+=1;
            let before=before.map(String::as_str).unwrap_or("—");
            let after=after.map(String::as_str).unwrap_or("—");
            let copy=format!("{key}\t{before}\t{after}");
            rows=rows.child(row().id(("property",i)).flex_none().h(px(30.)).cursor_pointer()
                .bg(rgb(if i%2==0 {PANEL}else{HEAD})).hover(|b|b.bg(rgb(HOVER)))
                .child(cell("name",key,SOFT)).child(cell("before",before,if changed{GOLD}else{TEXT})).child(cell("after",after,if changed{GREEN}else{TEXT}))
                .on_click(move |_,_,cx|cx.write_to_clipboard(gpui::ClipboardItem::new_string(copy.clone()))));
        }
        column().size_full().child(top)
            .child(row().flex_none().h(px(34.)).bg(rgb(BLACK))
                .child(cell("field","字段",MUTED)).child(cell("pinned",&format!("基准 · {}",self.pinned.0),GOLD)).child(cell("current",&format!("当前 · {}",current.0),GREEN)))
            .child(rows)
            .child(label(format!("显示 {total} 项   /   {diff} 处差异    ·    选择对象实时对照，单击行复制"),SOFT).p_2().flex_none())
    }
    fn trace(&self,mut top:Div, cx:&mut Context<Self>)->Div{
        let owner = self.owner.upgrade().unwrap();
        let s=owner.read(cx);
        let frame=s.session.profile.as_ref().and_then(Profile::selected_summary);
        top=top.child(tool("errors","仅错误",self.only_changed).on_click(cx.listener(|d,_,_,cx|{d.only_changed=!d.only_changed;cx.notify();})));
        let mut page=column().size_full().child(top)
            .child(div().px_3().py_2().bg(rgb(HEAD)).text_color(rgb(BLUE))
                .child(frame.unwrap_or_else(||"在主窗口按 F8 开始分析，单击柱形锁定要对照的帧。".into())));
        let mut list=column().id("logs").flex_1().min_h_0().overflow_y_scroll();
        for (i,entry) in s.session.logs.iter().enumerate().rev().filter(|(_,e)| !self.only_changed || e.failed).take(250){
            let text=entry.text.clone();
            let jump=entry.location.clone();
            let owner=self.owner.clone();
            list=list.child(div().id(("line",i)).flex_none().px_3().py_1().cursor_pointer()
                .text_color(rgb(if entry.failed{RED}else{TEXT})).hover(|b|b.bg(rgb(HOVER)))
                .child(text.clone()).on_click(move|_,_,cx|{
                    if let Some((path,line))=&jump {
                        let _=owner.update(cx,|s,_|s.open_script(path,*line));
                    } else {cx.write_to_clipboard(gpui::ClipboardItem::new_string(text.clone()));}
                }));
        }
        page=page.child(list).child(label("最新 250 条   ·   单击定位源码或复制消息",SOFT).p_2().flex_none());
        page
    }
}

fn relative(root:&Path,path:&Path)->String{
    path.strip_prefix(root).unwrap_or(path).to_string_lossy().into_owned()
}

impl Render for Desk{
    fn render(&mut self,_:&mut Window,cx:&mut Context<Self>)->impl IntoElement{
        let shell=column().size_full().bg(rgb(PANEL)).text_color(rgb(TEXT))
            .text_size(px(13.)).line_height(px(20.)).font_family("Microsoft YaHei UI");
        let Some(owner)=self.owner.upgrade() else{return shell;};
        let s=owner.read(cx);
        if s.doc.project_root!=self.root {return shell.child(label("主窗口已切换项目，请在新项目重新打开工具。",GOLD).p_3());}
        let top=row().px_3().h(px(46.)).flex_none().gap_2().bg(rgb(BLACK))
            .child(label(self.kind.title(),TEXT).font_weight(FontWeight::SEMIBOLD))
            .child(label(&s.doc.name,SOFT).flex_1().truncate());
        let body=match self.kind {
            Panel::Scenes | Panel::Changes => self.overview(top,cx),
            Panel::Compare => {
                let data=values(&s.doc);
                self.compare(top,data,cx)
            }
            Panel::Trace => self.trace(top,cx),
        };
        shell.child(body)
    }
}
