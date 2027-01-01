use super::*;
use document::Property;
use std::path::{Component, Path};

fn empty(value: &str) -> bool {
    matches!(value, "" | "无" | "（无）")
}

fn asset_type(kind: &str) -> (&str, &str) {
    match kind {
        "asset:AudioClip" => ("audio", "音频"),
        "asset:VideoClip" => ("video", "视频"),
        "asset:Texture" | "asset:Texture2D" => ("image", "图片"),
        "asset:Panorama" => ("image", "全景图"),
        "asset:Font" => ("file", "字体"),
        "asset:ColorLut" => ("image", "调色表"),
        "asset:VolumeProfile" => ("props", "后处理配置"),
        "asset:Stage2D" => ("scene", "2D 关卡"),
        "asset:Skeleton2D" => ("animation", "2D 骨骼"),
        _ => (
            "props",
            kind.strip_prefix("asset:DataAsset:").unwrap_or("资源"),
        ),
    }
}

pub(super) fn file_label(kind: &str, value: &str) -> String {
    if empty(value) {
        return format!("无（{}）", asset_type(kind).1);
    }
    let name = value.rsplit(['/', '\\']).next().unwrap_or(value);
    // Script assets in Resources may be addressed by an extensionless alias.
    if kind.starts_with("asset:DataAsset:") && !value.starts_with("Assets/") {
        format!("{name}.asset")
    } else {
        name.to_owned()
    }
}

fn menu_titles(kind: &str, items: &[String]) -> Vec<String> {
    let names: Vec<_> = items.iter().map(|item| file_label(kind, item)).collect();
    let mut counts = std::collections::HashMap::new();
    for name in &names {
        *counts.entry(name.to_lowercase()).or_insert(0) += 1;
    }
    names
        .into_iter()
        .zip(items)
        .map(|(mut name, item)| {
            if counts[&name.to_lowercase()] > 1 {
                let folder = item
                    .rsplit_once(['/', '\\'])
                    .map_or("", |(folder, _)| folder);
                name.push_str("    ·    ");
                let folder = if folder.is_empty() {
                    "根目录"
                } else {
                    folder.strip_prefix("Assets/").unwrap_or(folder)
                };
                name.push_str(&folder.replace(['/', '\\'], " › "));
            }
            name.replace('&', "&&")
        })
        .collect()
}

fn accepts(prop: &Property, path: &Path) -> bool {
    let Some(ext) = path.extension().and_then(|e| e.to_str()) else {
        return false;
    };
    if prop.kind.starts_with("asset:DataAsset:") {
        return ext.eq_ignore_ascii_case("asset");
    }
    prop.asset_extensions.as_ref().is_some_and(|types| {
        types
            .iter()
            .any(|t| t.trim_start_matches('.').eq_ignore_ascii_case(ext))
    })
}

// Embedded UI assets use names relative to Assets. Runtime properties use
// project-relative addresses. Never resolve a drop by its basename alone.
fn drop_value(
    root: &Path,
    path: &Path,
    prop: &Property,
    choices: &[String],
) -> Result<String, String> {
    let relative = path
        .strip_prefix(root.join("Assets"))
        .ok()
        .filter(|p| root.is_absolute() && p.components().all(|c| matches!(c, Component::Normal(_))))
        .and_then(Path::to_str)
        .ok_or("请先将文件放入当前项目的 Assets 文件夹。")?;
    if !accepts(prop, path) {
        let types = prop
            .asset_extensions
            .as_ref()
            .map(|list| list.join("、"))
            .unwrap_or_else(|| ".asset".into());
        return Err(format!(
            "请选择{}文件，支持 {types}。",
            asset_type(&prop.kind).1
        ));
    }
    let relative = relative.replace('\\', "/");
    if matches!(prop.kind.as_str(), "asset:Texture2D" | "asset:Font") {
        return Ok(relative);
    }
    let address = format!("Assets/{relative}");
    if prop.kind.starts_with("asset:DataAsset:") {
        // The bridge only offers an alias if it resolves unambiguously.
        let alias = relative
            .split('/')
            .skip_while(|s| !s.eq_ignore_ascii_case("Resources"))
            .skip(1)
            .collect::<Vec<_>>()
            .join("/");
        let alias = alias.rsplit_once('.').map(|(key, _)| key);
        return choices
            .iter()
            .skip(1)
            .find(|item| item.eq_ignore_ascii_case(&address))
            .or_else(|| {
                choices
                    .iter()
                    .skip(1)
                    .find(|item| alias.is_some_and(|key| item.eq_ignore_ascii_case(key)))
            })
            .cloned()
            .ok_or_else(|| format!("请选择 {} 类型的配置资源。", asset_type(&prop.kind).1));
    }
    Ok(address)
}

impl Studio {
    fn set_asset_field(&mut self, i: usize, j: usize, value: String) {
        let prop = &self.doc.nodes[self.doc.id].properties[i].fields[j];
        let Some(mixed) = self.doc.mixed(i, prop) else {
            return;
        };
        if !mixed && prop.value == value {
            return;
        }
        let message =
            json!({"op":"property", "id":self.doc.id, "index":i, "name":prop.name, "value":value});
        self.cancel_inspector_input();
        self.request(message);
    }

    fn pick_asset_field(&mut self, i: usize, j: usize, window: &Window, clear: bool) {
        if !self.inspector_ready() {
            return;
        }
        let prop = &self.doc.nodes[self.doc.id].properties[i].fields[j];
        let Some(items) = self.doc.references.get(&prop.kind) else {
            return;
        };
        let choice = if clear {
            Some(0)
        } else {
            let mut titles = menu_titles(&prop.kind, items);
            if self.doc.mixed(i, prop) == Some(false)
                && let Some(k) = items.iter().position(|item| prop.value == *item)
            {
                titles[k].insert_str(0, "✓  ");
            }
            commands::choose(titles.iter().map(String::as_str), window)
        };
        if let Some(value) = choice.and_then(|k| items.get(k)) {
            self.set_asset_field(i, j, value.clone());
        }
    }

    fn drop_asset_field(&mut self, i: usize, j: usize, path: &Path, external: bool) {
        if !self.inspector_ready() || self.session.playing {
            return;
        }
        let prop = &self.doc.nodes[self.doc.id].properties[i].fields[j];
        if external
            && matches!(prop.kind.as_str(), "asset:AudioClip" | "asset:VideoClip")
            && accepts(prop, path)
            && self.doc.project_root.is_absolute()
            && !path.starts_with(self.doc.project_root.join("Assets"))
        {
            let message = json!({"op":"property","id":self.doc.id,"index":i,"name":prop.name,
                "value":path,"importMedia":true});
            self.cancel_inspector_input();
            self.request(message);
            return;
        }
        let choices = self
            .doc
            .references
            .get(&prop.kind)
            .map_or(&[][..], Vec::as_slice);
        match drop_value(&self.doc.project_root, path, prop, choices) {
            Ok(value) => self.set_asset_field(i, j, value),
            Err(message) => self.error(message),
        }
    }

    // Dropping on an object or the surrounding inspector is unambiguous
    // only when there is exactly one compatible media source.
    pub(super) fn drop_media(&mut self, target: usize, path: &Path) {
        if !self.inspector_ready() {
            return;
        }
        let mut matches = self.doc.nodes[target]
            .properties
            .iter()
            .enumerate()
            .flat_map(|(i, component)| {
                component
                    .fields
                    .iter()
                    .enumerate()
                    .map(move |(j, p)| (i, j, p))
            })
            .filter(|(_, _, p)| {
                matches!(p.kind.as_str(), "asset:AudioClip" | "asset:VideoClip") && accepts(p, path)
            });
        let Some((i, j, _)) = matches.next() else {
            self.status = "请将资源拖到「细节」面板中对应的引用框。".into();
            return;
        };
        if matches.next().is_some() {
            self.status = "有多个匹配的组件，请拖到指定的引用框。".into();
            return;
        }
        if target != self.doc.id {
            self.select(target);
            if self.doc.id != target {
                return;
            }
        }
        self.drop_asset_field(i, j, path, false);
    }

    pub(super) fn asset_field(
        &self,
        i: usize,
        j: usize,
        title: Div,
        mixed: bool,
        cx: &mut Context<Self>,
    ) -> impl IntoElement + use<> {
        let prop = &self.doc.nodes[self.doc.id].properties[i].fields[j];
        let value = prop.value.as_str().unwrap_or_default();
        let (symbol, kind) = asset_type(&prop.kind);
        let (name, tint) = if mixed {
            ("—  多个值".to_owned(), GOLD)
        } else {
            (
                file_label(&prop.kind, value),
                if empty(value) { MUTED } else { TEXT },
            )
        };
        let mut tip = format!("{name}\n从项目面板拖入{kind}，或单击选择。");
        if let Some(hint) = &prop.tooltip {
            tip.push('\n');
            tip.push_str(hint);
        }
        if matches!(prop.kind.as_str(), "asset:AudioClip" | "asset:VideoClip") {
            tip.push_str("\n从资源管理器拖入项目外的文件会自动复制到项目。");
        }
        let owner = cx.weak_entity();
        let key = (i << 32) | j;
        let field = row()
            .id(("asset-value", key))
            .relative()
            .min_w_0()
            .flex_1()
            .h(px(21.))
            .bg(rgb(0x191919))
            .border_1()
            .border_color(rgb(EDGE))
            .rounded(px(2.))
            .px_1()
            .gap_1()
            .cursor_pointer()
            .hover(|b| b.border_color(rgb(SOFT)))
            .child(icon(
                symbol,
                if empty(value) || mixed { MUTED } else { BLUE },
                13.,
            ))
            .child(label(name, tint).min_w_0().truncate().flex_1())
            .when(mixed || !empty(value), |b| {
                b.child(
                    row()
                        .id(("clear-asset", key))
                        .size(px(16.))
                        .justify_center()
                        .rounded(px(2.))
                        .relative()
                        .children(checks::asset_clear_probe(self, prop, cx))
                        .hover(|b| b.bg(rgb(HOVER)))
                        .child(icon("close", SOFT, 12.))
                        .tooltip(|_, cx| cx.new(|_| Hint("清除引用")).into())
                        .on_mouse_down(
                            MouseButton::Left,
                            cx.listener(move |s, _, w, cx| {
                                cx.stop_propagation();
                                s.pick_asset_field(i, j, w, true);
                                cx.notify();
                            }),
                        ),
                )
            })
            .child(icon("focus", SOFT, 12.))
            .children(checks::asset_target_probe(self, prop, cx))
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(move |s, _, w, cx| {
                    s.pick_asset_field(i, j, w, false);
                    cx.notify();
                }),
            );
        row()
            .id(("field", key))
            .h(px(24.))
            .flex_none()
            .pl(px(18.))
            .pr(px(7.))
            .gap_1()
            .tooltip(move |_, cx| cx.new(|_| FieldHint(tip.clone())).into())
            .child(title)
            .child(field)
            .drag_over::<AssetDrag>(move |b, asset, _, cx| {
                let valid = asset.1.is_none()
                    && owner.upgrade().is_some_and(|owner| {
                        let s = owner.read(cx);
                        s.doc
                            .nodes
                            .get(s.doc.id)
                            .and_then(|node| node.properties.get(i))
                            .and_then(|component| component.fields.get(j))
                            .is_some_and(|prop| accepts(prop, &asset.0))
                    });
                b.bg(rgb(if valid { CURRENT } else { 0x653438 }))
            })
            .on_drop(cx.listener(move |s, asset: &AssetDrag, _, cx| {
                cx.stop_propagation();
                if asset.1.is_none() {
                    s.drop_asset_field(i, j, &asset.0, false);
                } else {
                    s.error("请拖入项目中的资源文件。");
                }
                cx.notify();
            }))
            .drag_over::<gpui::ExternalPaths>(|b, _, _, _| b.bg(rgb(CURRENT)))
            .on_drop(cx.listener(move |s, files: &gpui::ExternalPaths, _, cx| {
                cx.stop_propagation();
                if let [path] = files.paths() {
                    s.drop_asset_field(i, j, path, true);
                } else {
                    s.error("请每次只拖入一个文件。");
                }
                cx.notify();
            }))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn field(kind: &str, ext: &str) -> Property {
        serde_json::from_value(json!({
            "type":kind, "name":"File", "value":"无", "assetExtensions":[ext]
        }))
        .unwrap()
    }

    #[test]
    fn file_names_are_short_and_same_names_are_distinct_in_the_picker() {
        let kind = "asset:AudioClip";
        assert_eq!(file_label(kind, r"Assets\游戏音效\提示.wav"), "提示.wav");
        assert_eq!(file_label(kind, "无"), "无（音频）");
        let items = [
            "无",
            "Assets/战斗/提示.wav",
            "Assets/菜单/提示.wav",
            "Assets/音乐/a&b.mp3",
        ]
        .map(String::from);
        assert_eq!(
            menu_titles(kind, &items),
            [
                "无（音频）",
                "提示.wav    ·    战斗",
                "提示.wav    ·    菜单",
                "a&&b.mp3"
            ]
        );
    }

    #[test]
    fn drop_preserves_the_relative_address_and_checks_folder_and_type() {
        let root = std::env::current_dir().unwrap();
        let audio = field("asset:AudioClip", ".wav");
        let clip = root.join("Assets/游戏音效/提示.WAV");
        assert_eq!(
            drop_value(&root, &clip, &audio, &[]).unwrap(),
            "Assets/游戏音效/提示.WAV"
        );
        assert!(drop_value(&root, &root.join("Assets/提示.png"), &audio, &[]).is_err());
        assert!(drop_value(&root, &root.join("Assets/../提示.wav"), &audio, &[]).is_err());
        assert!(drop_value(&root, &root.join("Assets2/提示.wav"), &audio, &[]).is_err());
        let image = root.join("Assets/界面/按钮.png");
        for (kind, expected) in [
            ("asset:Texture2D", "界面/按钮.png"),
            ("asset:Texture", "Assets/界面/按钮.png"),
        ] {
            assert_eq!(
                drop_value(&root, &image, &field(kind, ".png"), &[]).unwrap(),
                expected
            );
        }
        assert_eq!(
            drop_value(
                &root,
                &root.join("Assets/字体/宋体.ttf"),
                &field("asset:Font", ".ttf"),
                &[]
            )
            .unwrap(),
            "字体/宋体.ttf"
        );
    }

    #[test]
    fn only_use_a_data_asset_alias_offered_by_the_bridge() {
        let root = std::env::current_dir().unwrap();
        let kind = "asset:DataAsset:Item";
        let prop = field(kind, ".asset");
        let choices = [
            "（无）",
            "道具/剑",
            "Assets/One/Resources/Twin.asset",
            "Assets/Two/Resources/Twin.asset",
        ]
        .map(String::from);
        let value = |file: &str| drop_value(&root, &root.join(file), &prop, &choices);
        assert_eq!(file_label(kind, "道具/剑"), "剑.asset");
        assert_eq!(value("Assets/Resources/道具/剑.asset").unwrap(), "道具/剑");
        assert_eq!(value(&choices[3]).unwrap(), choices[3]);
        assert!(value("Assets/道具/剑.asset").is_err());
        assert!(value("Assets/Resources/Twin.asset").is_err());
    }
}
