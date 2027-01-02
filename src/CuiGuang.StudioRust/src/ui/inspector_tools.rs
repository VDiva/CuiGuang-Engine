use super::*;

impl Session {
    pub(crate) fn load_field_favorites(&mut self) {
        self.favorite_fields = layout::location()
            .and_then(|path| std::fs::read(path.with_file_name("inspector-favorites.json")).ok())
            .and_then(|data| serde_json::from_slice(&data).ok()).unwrap_or_default();
    }

    fn store_field_favorites(&self) -> std::io::Result<()> {
        let Some(path) = layout::location().map(|path| path.with_file_name("inspector-favorites.json")) else {
            return Err(std::io::Error::other("没有可用的用户配置目录"));
        };
        std::fs::create_dir_all(path.parent().unwrap())?;
        let temp = path.with_extension(format!("{}.tmp", std::process::id()));
        std::fs::write(&temp,serde_json::to_vec_pretty(&self.favorite_fields)?)?;
        std::fs::rename(temp,path)
    }
}

impl Studio {
    pub(super) fn favorite_key(&self, i: usize, j: usize) -> String {
        let component = &self.doc.nodes[self.doc.id].properties[i];
        format!("{}::{}",component.name,component.fields[j].name)
    }

    pub(super) fn field_caption(&self,i:usize,j:usize,count:usize,caption:&str,width:f32,selection:Option<Arc<Vec<usize>>>,cx:&mut Context<Self>) -> Div {
        let key = self.favorite_key(i,j);
        let starred = self.session.favorite_fields.contains(&key);
        let object = self.doc.id;
        let view_key = self.doc.nodes[object].view_key;
        row().w(px(width)).flex_none().gap(px(3.))
            .when(starred,|b| b.child(icon("star", GOLD, 12.)))
            .child(label(caption,TEXT).truncate().flex_1())
            .on_mouse_down(MouseButton::Right,cx.listener(move|s,_,w,cx|{
                cx.stop_propagation();
                if !s.inspector_ready() || s.doc.id!=object || s.doc.nodes.get(object).is_none_or(|n| n.view_key!=view_key)
                    || selection.as_deref().is_some_and(|ids| ids!=&s.doc.ids()) || (selection.is_none() && !s.doc.group.is_empty()) { return; }
                let Some(info)=s.doc.nodes[object].properties.get(i) else { return; };
                if j+count>info.fields.len() || s.favorite_key(i,j)!=key { return; }
                let names:Vec<_>=info.fields[j..j+count].iter().map(|field| field.name.clone()).collect();
                let mut menu=vec![if starred { "取消收藏" } else { "收藏此属性" }];
                let reset=if !s.doc.group.is_empty() {format!("重置此属性（{} 个对象）",s.doc.group.len())}
                    else { "重置此属性".to_owned() };
                if !s.session.playing { menu.push(&reset); }
                match commands::choose(menu.into_iter(),w) {
                    Some(0)=>{
                        if !s.session.favorite_fields.remove(&key) { s.session.favorite_fields.insert(key.clone()); }
                        if let Err(error)=s.session.store_field_favorites(){s.error(format!("属性收藏仅本次有效，{error}"));}
                    }
                    Some(1) if !s.session.playing=>{
                        s.cancel_inspector_input();
                        s.request(json!({"op":"resetProperty","id":object,"ids":s.doc.ids(),"index":i,"names":names}));
                    }
                    _=>return,
                }
                cx.notify();
            }))
    }

    pub(super) fn pin_inspector_button(&self, cx: &mut Context<Self>) -> impl IntoElement + use<> {
        let pinned = self.session.pinned_inspector.is_some();
        row().id("pin-inspector").gap_1().h(px(24.)).px_1().cursor_pointer()
            .rounded(px(3.)).hover(|b| b.bg(rgb(HOVER)))
            .child(icon(if pinned { "lock" } else { "pin" }, if pinned { BLUE } else { SOFT }, 15.))
            .when(pinned, |b| b.child(label("已锁定", BLUE)))
            .tooltip(move |_,cx| cx.new(|_| Hint(if pinned { "解锁并跟随当前选择" } else {
                "锁定细节面板，浏览资源和其他对象时保持当前对象"
            })).into())
            .on_click(cx.listener(|s,_,_,cx| {
                if s.session.pinned_inspector.take().is_none() {
                    s.session.pinned_inspector = s.doc.nodes.get(s.doc.id).map(|n| n.view_key);
                }
                cx.notify();
            }))
    }

    // A different scene selection must never accidentally edit the pinned object.
    // Render current values from the live document, then explicitly restore edit focus.
    pub(super) fn pinned_details(&self, index: usize, cx: &mut Context<Self>) -> Div {
        let node = &self.doc.nodes[index];
        let key = node.view_key;
        let pair = |name: &str, value: String| row().gap_2().px_3().h(px(23.)).flex_none()
            .child(label(name, SOFT).w(px(self.axis_label_width())).truncate())
            .child(label(value, TEXT).flex_1().truncate());
        let mut body = column().pb_4().flex_none().child(heading("move","变换").px_2().h(px(28.)));
        for (axis, name) in ["位置","旋转","缩放"].into_iter().enumerate() {
            let v = &node.state.values[axis*3..axis*3+3];
            body = body.child(pair(name, format!("{:.3}    {:.3}    {:.3}", v[0],v[1],v[2])));
        }
        for (component, info) in node.components.iter().zip(&node.properties) {
            let name = component.trim_end_matches("Component");
            let title = if name == "Script" { info.name.as_str() } else {
                picker::COMPONENTS.iter().find(|(_, kind)| kind.eq_ignore_ascii_case(name))
                    .and_then(|(path,_)| path.rsplit('/').next()).unwrap_or(name)
            };
            body = body.child(row().h(px(27.)).px_2().bg(rgb(HEAD)).child(label(title,BLUE).truncate()));
            for field in &info.fields {
                if !relevant(component, &info.fields, &field.name) { continue; }
                let text = field.value.as_str().map(str::to_owned).unwrap_or_else(||field.value.to_string());
                let display = field.options.as_ref().zip(field.option_labels.as_ref())
                    .and_then(|(options,labels)| labels.get(options.iter().position(|item| item==&text)?))
                    .cloned().unwrap_or(text);
                let display = if field.kind.starts_with("asset:") {
                    asset_field::file_label(&field.kind, &display)
                } else { display };
                body = body.child(pair(property_caption(component,field), display));
            }
        }
        column().flex_1().min_h_0().bg(rgb(PANEL))
            .child(row().h(px(30.)).flex_none().bg(rgb(BLACK))
                .child(panel_title("props","细节",layout::Panel::Details,cx))
                .child(div().flex_1()).child(self.pin_inspector_button(cx)))
            .child(row().gap_2().px_2().h(px(32.)).flex_none()
                .child(label(node.name.clone(),TEXT).truncate().flex_1())
                .child(label("定位并编辑",BLUE).id("edit-pinned").cursor_pointer()
                    .on_click(cx.listener(move |s,_,_,cx| {
                        if let Some(id) = s.doc.nodes.iter().position(|n| n.view_key == key) {
                            s.select(id);
                            s.reveal();
                            cx.notify();
                        }
                    }))))
            .child(div().id("pinned-fields").flex_1().min_h_0().overflow_y_scroll().child(body))
    }
}

// Unknown values and mixed selections keep every field accessible.
pub(super) fn relevant(component: &str, fields: &[document::Property], name: &str) -> bool {
    let value = |key: &str| fields.iter().find(|p| p.name == key).and_then(|p| p.value.as_str());
    if let Some(field) = fields.iter().find(|p|p.name==name)
        && let (Some(key),Some(expected)) = (field.show_if.as_deref(),field.show_value.as_deref())
        && let Some(actual) = value(key) {
        return actual.eq_ignore_ascii_case(expected);
    }
    let is = |key, expected: &str| value(key).is_some_and(|v| v.eq_ignore_ascii_case(expected));
    match (component, name.split('.').next().unwrap_or(name)) {
        ("CameraComponent", "FieldOfView") => !is("Orthographic","true"),
        ("CameraComponent", "OrthographicSize") => !is("Orthographic","false"),
        ("CameraComponent", "ClearColor") => !is("SolidBackground","false"),
        ("LightComponent", "InnerAngle" | "OuterAngle" | "CookiePath") => !matches!(value("Kind"),Some("Point"|"Directional")),
        ("LightComponent", "Range") => !is("Kind","Directional"),
        ("AudioSourceComponent","MinDistance"|"MaxDistance") => !is("Spatial","false"),
        ("VisualLogicComponent","Key") => value("Event").is_none_or(|v| v=="KeyPress"),
        ("VisualLogicComponent","Interval") => value("Event").is_none_or(|v| v=="Timer"),
        ("VisualLogicComponent","Target") => !matches!(value("Action"),Some("None"|"Restart"|"Pause"|"AddScore")),
        ("CanvasComponent","RenderCamera"|"PlaneDistance") => !matches!(value("RenderMode"), Some("ScreenSpaceOverlay"|"WorldSpace")),
        ("CanvasComponent","ReferenceResolution"|"ScreenMatchMode") => !is("ScaleMode","0"),
        ("CanvasComponent","ScaleFactor") => !is("ScaleMode","1"),
        ("CanvasComponent","MatchWidthOrHeight") => !is("ScaleMode","0") && !matches!(value("ScreenMatchMode"),Some("1"|"2")),
        ("PostProcessVolumeComponent","Size"|"BlendDistance") => !is("IsGlobal","true"),
        ("PostProcessVolumeComponent","MinExposure"|"MaxExposure"|"AdaptationSpeed"|"AdaptationDownSpeed"|"ExposureLowPercent"|"ExposureHighPercent"|"MeterCenterWeight") => !is("AutoExposure","false"),
        _ => true,
    }
}

#[test]
fn conditions_keep_unknowns_visible_and_preserve_custom_script_fields() {
    let fields: Vec<document::Property> = serde_json::from_value(json!([
        {"name":"Orthographic","type":"bool","value":"True"},
        {"name":"Kind","type":"enum","value":"Point"}
    ])).unwrap();
    assert!(!relevant("CameraComponent", &fields, "FieldOfView"));
    assert!(relevant("CameraComponent", &fields, "OrthographicSize"));
    assert!(!relevant("LightComponent", &fields, "InnerAngle"));
    assert!(relevant("LightComponent", &fields, "Range"));
    assert!(relevant("CameraComponent", &[], "FieldOfView"));
    assert!(relevant("ScriptComponent", &fields, "FieldOfView"));
    let script: Vec<document::Property> = serde_json::from_value(json!([
        {"name":"Ready","type":"bool","value":"False"},
        {"name":"Speed","type":"float","value":"1","showIf":"Ready","showValue":"true"}
    ])).unwrap();
    assert!(!relevant("ScriptComponent",&script,"Speed"));
    assert!(relevant("ScriptComponent",&script[1..],"Speed"));
}
