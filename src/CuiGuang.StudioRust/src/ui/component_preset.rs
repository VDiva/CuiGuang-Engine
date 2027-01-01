use super::*;
use serde::{Deserialize, Serialize};
use std::io::{Read, Write};

#[derive(Serialize,Deserialize)]
#[serde(deny_unknown_fields)]
struct FieldValue { name:String, kind:String, value:String }

#[derive(Serialize,Deserialize)]
#[serde(deny_unknown_fields)]
struct Preset { version:u8, component:String, name:String, fields:Vec<FieldValue> }

impl Preset {
    fn capture(node:&document::Node,index:usize) -> Option<Self> {
        let info = node.properties.get(index)?;
        let fields:Vec<_> = info.fields.iter().filter(|p| {
            matches!(p.kind.as_str(),"float"|"int"|"bool"|"enum"|"rgb"|"argb") &&
                !matches!(p.name.as_str(),"Enabled"|"IsMain")
        }).map(|p| FieldValue {
            name:p.name.clone(), kind:p.kind.clone(),
            value:p.value.as_str().map(str::to_owned).unwrap_or_else(||p.value.to_string())
        }).collect();
        if fields.is_empty() || fields.len()>512 {return None;}
        Some(Self {version:1,component:node.components.get(index)?.clone(),name:info.name.clone(),fields})
    }

    fn load(path:&std::path::Path) -> Result<Self,String> {
        if !path.extension().is_some_and(|ext|ext.eq_ignore_ascii_case("cgpreset")) {
            return Err("请选择 .cgpreset 文件。".into());
        }
        let mut data=Vec::new();
        std::fs::File::open(path).and_then(|f|f.take(262145).read_to_end(&mut data))
            .map_err(|e|e.to_string())?;
        if data.len()>262144 { return Err("预设不能超过 256 KiB。".into()); }
        serde_json::from_slice(&data).map_err(|e|format!("读取预设失败  {e}"))
    }
}

impl Studio {
    pub(super) fn save_component_preset(&mut self,index:usize,cx:&mut Context<Self>) {
        let Some(preset) = Preset::capture(&self.doc.nodes[self.doc.id],index) else {
            self.error("此组件没有可保存的数值属性或超过 512 项。");
            return;
        };
        let folder=if self.doc.project_root.is_dir() { self.doc.project_root.clone() }
            else { std::env::current_dir().unwrap_or_default() };
        let name=format!("{}.cgpreset",preset.component.trim_end_matches("Component"));
        let task=cx.prompt_for_new_path(&folder,Some(&name));
        cx.spawn(async move|this,cx|{
            let mut path=match task.await {
                Ok(Ok(Some(path)))=>path,
                Ok(Err(error))=>{let _=this.update(cx,|s,cx| { s.error(error.to_string());cx.notify(); });return;}
                _=>return,
            };
            path.set_extension("cgpreset");
            let destination=path.clone();
            let result=cx.background_executor().spawn(async move{
                let bytes=serde_json::to_vec_pretty(&preset)?;
                if bytes.len()>262144 {return Err(std::io::Error::other("预设不能超过 256 KiB。"));}
                std::fs::File::create_new(destination)?.write_all(&bytes)
            }).await;
            let _=this.update(cx,|s,cx|{
                match result {
                    Ok(())=>s.log(format!("已保存组件数值预设  {}",path.display())),
                    Err(error)=>s.error(format!("未保存预设，请使用未占用的文件名  {error}")),
                }
                cx.notify();
            });
        }).detach();
    }

    pub(super) fn load_component_preset(&mut self,index:usize,cx:&mut Context<Self>) {
        let ids=self.doc.ids();
        let keys:Vec<_>=ids.iter().map(|&i| self.doc.nodes[i].view_key).collect();
        let revision=self.reqs.next;
        let task=cx.prompt_for_paths(gpui::PathPromptOptions {
            files:true,directories:false,multiple:false,prompt:Some("应用组件数值预设 (.cgpreset)".into())
        });
        cx.spawn(async move |this,cx|{
            let path=match task.await {
                Ok(Ok(Some(mut paths))) if paths.len()==1 => paths.remove(0),
                Ok(Err(error))=>{let _=this.update(cx,|s,cx| { s.error(error.to_string());cx.notify(); });return;}
                _=>return,
            };
            let result=cx.background_executor().spawn(async move{ Preset::load(&path) }).await;
            let _=this.update(cx,|s,cx|{
                if !s.inspector_ready() || s.session.playing || s.reqs.next!=revision || s.doc.ids()!=ids
                    || !ids.iter().map(|&i| s.doc.nodes[i].view_key).eq(keys) {
                    s.error("场景或选择已改变，未应用组件预设。");
                } else {
                    match result {
                        Err(error)=>s.error(error),
                        Ok(preset)=>s.request(json!({"op":"applyComponentPreset","id":s.doc.id,"ids":ids,"index":index,"preset":preset})),
                    }
                }
                cx.notify();
            });
        }).detach();
    }
}

#[test]
fn component_preset_excludes_identity_paths_and_scene_references() {
    let node:document::Node=serde_json::from_value(json!({
        "name":"Camera","source":"","parent":-1,"triangles":0,"meshes":0,"enabled":true,"values":[0,0,0,0,0,0,1,1,1],
        "components":["CameraComponent"],"properties":[{"name":"CameraComponent","fields":[
            {"name":"IsMain","type":"bool","value":"True"},
            {"name":"File","type":"string","value":"File.txt"},
            {"name":"Camera","type":"ref:Camera","value":"target"},
            {"name":"FieldOfView","type":"float","value":"62"}
        ]}]
    })).unwrap();
    let preset=Preset::capture(&node,0).unwrap();
    assert_eq!(preset.fields.len(),1);
    assert_eq!(preset.fields[0].name,"FieldOfView");
}
