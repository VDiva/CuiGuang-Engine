use serde::Deserialize;
use std::{
    cell::OnceCell,
    collections::{HashMap, HashSet},
    path::PathBuf,
};

#[derive(Clone, Copy, Deserialize, PartialEq, Debug)]
pub struct Transform {
    pub values: [f32; 9],
    pub enabled: bool,
}

#[derive(Deserialize)]
pub struct ComponentInfo {
    #[serde(default)]
    pub name: String,
    pub fields: Vec<Property>,
}
#[derive(Deserialize)]
pub struct Property {
    pub name: String,
    #[serde(default,rename="showIf")]
    pub show_if: Option<String>,
    #[serde(default,rename="showValue")]
    pub show_value: Option<String>,
    #[serde(default)]
    pub caption: Option<String>,
    #[serde(default, rename = "optionLabels")]
    pub option_labels: Option<Vec<String>>,
    #[serde(default, rename = "assetExtensions")]
    pub asset_extensions: Option<Vec<String>>,
    pub value: serde_json::Value,
    #[serde(rename = "type")]
    pub kind: String,
    #[serde(default)]
    pub options: Option<Vec<String>>,
    #[serde(default)]
    pub header: Option<String>,
    #[serde(default)]
    pub tooltip: Option<String>,
    #[serde(default)]
    pub range: Option<crate::slider::Limits>,
    #[serde(default, rename = "primaryLight")]
    pub primary_light: bool,
    #[serde(default, rename = "solidBackground")]
    pub solid_background: bool,
    #[serde(default, rename = "driveSun")]
    pub drive_sun: bool,
}
#[derive(Deserialize)]
pub struct PlayEdit {
    pub ticket: u64,
    pub name: String,
    pub before: String,
    pub after: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct LayerUpdate {
    id: usize,
    view_key: u64,
    layer: u8,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct StateUpdate {
    id: usize,
    view_key: u64,
    values: Option<[f32; 9]>,
    enabled: Option<bool>,
}

#[derive(Deserialize)]
struct FlagUpdate {
    component: String,
    field: String,
    changes: Vec<FlagValue>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct FlagValue {
    id: usize,
    view_key: u64,
    slot: usize,
    value: bool,
    #[serde(skip)]
    field_index: usize,
}

#[derive(Deserialize)]
pub struct Node {
    #[serde(default, rename = "viewKey")]
    pub view_key: u64,
    pub name: String,
    #[serde(default)]
    pub layer: u8,
    #[serde(default)]
    pub prefab: Option<PathBuf>,
    #[serde(default)]
    pub controller: Option<PathBuf>,
    #[serde(default, rename = "animationSource")]
    pub animation_source: Option<String>,
    #[serde(default, rename = "modelSource")]
    pub model_source: Option<PathBuf>,
    pub parent: i32,
    #[serde(default, rename = "canEditAnchors")]
    pub can_edit_anchors: bool,
    pub source: String,
    pub triangles: u64,
    pub meshes: usize,
    #[serde(default, rename = "meshTints")]
    pub mesh_tints: Vec<Property>,
    #[serde(default, rename = "playEdits")]
    pub play_edits: Vec<PlayEdit>,
    pub components: Vec<String>,
    #[serde(default)]
    pub properties: Vec<ComponentInfo>,
    #[serde(flatten)]
    pub state: Transform,
}

impl Node {
    pub fn same_field(&self, next: &Self, component: usize, field: usize) -> bool {
        let Some((a, b)) = self.properties.get(component).zip(next.properties.get(component)) else {
            return false;
        };
        self.components == next.components && a.name == b.name &&
            a.fields.get(field).zip(b.fields.get(field))
                .is_some_and(|(a, b)| a.name == b.name && a.kind == b.kind)
    }
}

#[derive(Deserialize)]
pub struct PlayHierarchy {
    pub revision: u64,
    pub id: i32,
    #[serde(default)]
    name: String,
    #[serde(default)]
    parents: Vec<i32>,
    #[serde(default)]
    persistent: HashSet<usize>,
    extra: Option<Vec<Node>>,
}

struct PlayTree {
    original: Vec<i32>,
    name: String,
    revision: u64,
    persistent: HashSet<usize>,
    folded: [bool; 2],
    count: usize,
}

#[derive(Default, Deserialize)]
pub struct Document {
    #[serde(default)]
    pub ortho: bool,
    #[serde(default)]
    pub references: std::collections::HashMap<String, Vec<String>>,
    pub nodes: Vec<Node>,
    pub name: String,
    pub device: String,
    pub path: PathBuf,
    #[serde(default, rename = "projectRoot")]
    pub project_root: PathBuf,
    #[serde(default, rename = "layerLabels")]
    pub layer_labels: Vec<String>,
    #[serde(default, rename = "projectExplicit")]
    pub project_explicit: bool,
    #[serde(default, rename = "projectFile")]
    pub project_file: PathBuf,
    pub id: usize,
    #[serde(skip)]
    pub group: HashSet<usize>,
    #[serde(skip)]
    pub anchor: Option<usize>,
    #[serde(skip)]
    collapsed: HashSet<usize>,
    #[serde(skip)]
    visible: OnceCell<Vec<(usize, usize, bool)>>,
    #[serde(skip)]
    play: Option<PlayTree>,
    #[serde(default)]
    pub dirty: bool,
    #[serde(default, rename = "canUndo")]
    pub undo: bool,
    #[serde(default, rename = "canRedo")]
    pub redo: bool,
    #[serde(skip)]
    pub filter: String,
}

impl Document {
    pub fn layer_name(&self, layer: u8) -> Option<&str> {
        self.layer_labels.get(usize::from(layer))
            .and_then(|label| label.split_once(" · ").map(|(_, name)| name))
            .or((layer == 0).then_some("Default"))
    }

    pub fn selected_layer(&self) -> Option<u8> {
        let layer = self.nodes.get(self.id)?.layer;
        self.group.iter().all(|&id| self.nodes[id].layer == layer).then_some(layer)
    }

    // Keep document indices stable, including slots removed by a script.
    // Only the live hierarchy can append nodes after the document's last ID.
    pub fn play_hierarchy(&mut self, data: PlayHierarchy) {
        let mut play = self.play.take().unwrap_or_else(|| PlayTree {
            original: self.nodes.iter().map(|n| n.parent).collect(),
            name: String::new(), revision: 0, persistent: HashSet::new(), folded: [false; 2], count: 0,
        });
        self.visible.take();
        let base = play.original.len();
        let remapped = play.revision != data.revision;
        if remapped {
            self.collapsed.retain(|&i| i < base);
            self.group.retain(|&i| i < base);
        }
        if data.revision == 0 {
            self.nodes.truncate(base);
            for (node, parent) in self.nodes.iter_mut().zip(play.original) {
                node.parent = parent;
            }
        } else {
            if let Some(nodes) = data.extra {
                self.nodes.truncate(base);
                self.nodes.extend(nodes);
            }
            play.count = data.parents.iter().filter(|&&p| p != -2).count();
            for (node, parent) in self.nodes.iter_mut().zip(data.parents) {
                node.parent = parent;
            }
            play.name = data.name;
            play.revision = data.revision;
            play.persistent = data.persistent;
            if play.persistent.is_empty() {
                play.folded = [false; 2];
            }
            self.play = Some(play);
        }
        self.group.retain(|&i| self.nodes[i].parent != -2);
        if (data.id as usize) < self.nodes.len() && (self.id != data.id as usize || remapped && self.id >= base) {
            self.select(data.id as usize);
        } else if self.id >= self.nodes.len() {
            self.select(0);
        }
    }

    pub fn scene_name(&self) -> &str {
        self.play.as_ref().map_or(&self.name, |p| &p.name)
    }
    pub fn object_count(&self) -> usize {
        self.play.as_ref().map_or(self.nodes.len(), |p| p.count)
    }
    pub fn runtime_only_selection(&self) -> bool {
        self.play.as_ref().is_some_and(|p| self.id >= p.original.len()
            || self.group.iter().any(|&i| i >= p.original.len()))
    }
    pub fn play_revision(&self) -> Option<u64> {
        self.play.as_ref().map(|p| p.revision)
    }
    pub fn persistent_root(&self, id: usize) -> bool {
        self.play.as_ref().is_some_and(|p| p.persistent.contains(&id))
    }
    pub fn scene_folded(&self, group: usize) -> bool {
        self.play.as_ref().is_some_and(|p| p.folded[group])
    }
    pub fn toggle_scene(&mut self, group: usize) {
        if let Some(play) = &mut self.play {
            play.folded[group] = !play.folded[group];
            self.visible.take();
        }
    }
    // The two group headings are display rows only. They must never become
    // object IDs for keyboard navigation, range selection or drag and drop.
    pub fn scene_divider(&self) -> Option<usize> {
        let play = self.play.as_ref()?;
        if play.persistent.is_empty() || !self.filter.trim().is_empty() {
            return None;
        }
        Some(self.rows().iter().take_while(|(id, depth, _)| *depth > 0 || play.persistent.contains(id)).count())
    }
    pub fn reveal_scene(&mut self) {
        if let Some(play) = &mut self.play {
            let mut root = self.id;
            while self.nodes[root].parent >= 0 {
                root = self.nodes[root].parent as usize;
            }
            let group = usize::from(!play.persistent.contains(&root));
            if std::mem::take(&mut play.folded[group]) {
                self.visible.take();
            }
        }
    }

    pub fn dirty(&self) -> bool {
        self.dirty
    }
    pub fn set_filter(&mut self, text: String) {
        if self.filter != text {
            self.filter = text;
            self.visible.take();
        }
    }
    pub fn apply_layers(&mut self, value: serde_json::Value) -> bool {
        let Ok(changes) = serde_json::from_value::<Vec<LayerUpdate>>(value) else {
            return false;
        };
        // A structural edit may reuse an index. Check the whole reply before
        // touching any node, including edits outside the current selection.
        if changes.is_empty() || changes.iter().any(|c| {
            c.layer >= 32 || c.view_key == 0 ||
                self.nodes.get(c.id).is_none_or(|node| node.view_key != c.view_key)
        }) {
            return false;
        }
        for change in changes {
            self.nodes[change.id].layer = change.layer;
        }
        true
    }

    pub fn apply_states(&mut self, value: serde_json::Value) -> bool {
        let Ok(changes) = serde_json::from_value::<Vec<StateUpdate>>(value) else {
            return false;
        };
        // Validate the complete group before changing the first object. A
        // visibility reply must not replace a more recent transform, or vice versa.
        if changes.is_empty() || changes.iter().any(|c| {
            c.view_key == 0 || self.nodes.get(c.id).is_none_or(|node| node.view_key != c.view_key)
                || c.enabled.is_some() == c.values.is_some()
                || c.values.is_some_and(|v| v.iter().any(|n| !n.is_finite()))
        }) {
            return false;
        }
        for change in changes {
            let state = &mut self.nodes[change.id].state;
            if let Some(values) = change.values {
                state.values = values;
            }
            if let Some(enabled) = change.enabled {
                state.enabled = enabled;
            }
        }
        true
    }

    pub fn apply_flags(&mut self, value: serde_json::Value) -> bool {
        let Ok(mut batch) = serde_json::from_value::<FlagUpdate>(value) else {
            return false;
        };
        if batch.changes.is_empty() {
            return false;
        }
        // Components can repeat, and the same occurrence can have a different
        // slot on each object. Validate all targets before writing any field.
        for change in &mut batch.changes {
            let Some(node) = self.nodes.get(change.id) else { return false };
            if change.view_key == 0 || node.view_key != change.view_key
                || node.components.get(change.slot) != Some(&batch.component) {
                return false;
            }
            let Some(component) = node.properties.get(change.slot) else { return false };
            if component.name != batch.component {
                return false;
            }
            let Some(index) = component.fields.iter().position(|field| {
                field.name == batch.field && field.kind == "bool" && field.value.is_string()
            }) else { return false };
            change.field_index = index;
        }
        for change in batch.changes {
            let component = &mut self.nodes[change.id].properties[change.slot];
            let field = &mut component.fields[change.field_index];
            field.value = serde_json::Value::from(if change.value { "True" } else { "False" });
        }
        true
    }

    pub fn update_node(&mut self, index: usize, node: Node) {
        if let Some(slot) = self.nodes.get_mut(index) {
            let structure_changed = slot.parent != node.parent
                || (!self.filter.is_empty()
                    && (slot.name != node.name || slot.components != node.components));
            *slot = node;
            if structure_changed {
                self.visible.take();
            }
        }
    }

    pub fn replace_nodes(&mut self, nodes: Vec<Node>, selection: usize) {
        if !self.collapsed.is_empty() {
            // Bridge view keys follow objects through a structural undo.
            // Map only folded objects. Renaming, reparenting and inserting a
            // same-name sibling must not move the fold to a different object.
            let mut wanted = HashMap::with_capacity(self.collapsed.len());
            let mut legacy = Vec::new();
            for &old in &self.collapsed {
                if let Some(node) = self.nodes.get(old) {
                    if node.view_key == 0 {
                        legacy.push(old);
                    } else {
                        wanted.insert(node.view_key, old);
                    }
                }
            }
            let mut preserved = HashSet::new();
            for (i, node) in nodes.iter().enumerate() {
                if wanted.remove(&node.view_key).is_some() {
                    preserved.insert(i);
                    if wanted.is_empty() { break; }
                }
            }
            // A wholly replaced document (e.g. restoring a file) can get a
            // fresh set of keys. Within the same document a missing key means
            // deletion, so never transfer a fold to a replacement by index.
            if !wanted.is_empty() && preserved.is_empty() {
                let known: HashSet<_> = self.nodes.iter().map(|n| n.view_key).filter(|&k| k != 0).collect();
                if !nodes.iter().any(|n| known.contains(&n.view_key)) {
                    legacy.extend(wanted.into_values());
                }
            }
            if !legacy.is_empty() {
                let mut paths = HashMap::new();
                let old_keys = node_keys(&self.nodes, &mut paths);
                let new_keys = node_keys(&nodes, &mut paths);
                let new_index: HashMap<_, usize> = new_keys.into_iter()
                    .enumerate().map(|(i, key)| (key, i)).collect();
                for old in legacy {
                    if let Some(&mapped) = new_index.get(&old_keys[old]) {
                        preserved.insert(mapped);
                    } else if self.nodes[old].view_key == 0 && self.nodes.len() == nodes.len()
                        && nodes[old].view_key == 0 && nodes[old].parent == self.nodes[old].parent
                        && nodes[old].source == self.nodes[old].source {
                        preserved.insert(old);
                    }
                }
            }
            self.collapsed = preserved;
        }
        self.nodes = nodes;
        self.visible.take();
        self.select(selection);
    }

    pub fn select(&mut self, index: usize) {
        self.group.clear();
        self.anchor = Some(index);
        self.id = index;
        let mut node = &self.nodes[index];
        while node.parent >= 0 {
            let parent = node.parent as usize;
            if self.collapsed.remove(&parent) {
                self.visible.take();
            }
            node = &self.nodes[parent];
        }
    }

    pub fn ids(&self) -> Vec<usize> {
        let mut ids = vec![self.id];
        ids.extend(self.group.iter().copied().filter(|&i| i != self.id));
        ids[1..].sort_unstable();
        ids
    }
    pub fn extend(&mut self, index: usize, toggle: bool, range: bool) {
        let anchor = self.anchor.unwrap_or(self.id);
        let mut selected = std::mem::take(&mut self.group);
        selected.insert(self.id);
        let mut next = index;
        if range {
            let rows = self.rows();
            if !toggle {
                selected.clear();
            }
            if let (Some(a), Some(b)) = (
                rows.iter().position(|r| r.0 == anchor),
                rows.iter().position(|r| r.0 == index),
            ) {
                selected.extend(rows[a.min(b)..=a.max(b)].iter().map(|r| r.0));
            }
            selected.insert(index);
        } else if toggle {
            if selected.len() > 1 && selected.remove(&index) {
                next = if index == self.id {
                    *selected.iter().min().unwrap()
                } else {
                    self.id
                };
            } else {
                selected.insert(index);
            }
        } else {
            selected.clear();
        }
        self.select(next);
        if range {
            self.anchor = Some(anchor);
        }
        if selected.len() > 1 {
            self.group = selected;
        }
    }

    pub fn is_collapsed(&self, index: usize) -> bool {
        self.collapsed.contains(&index)
    }

    pub fn toggle_branch(&mut self, index: usize) {
        if !self.collapsed.insert(index) {
            self.collapsed.remove(&index);
        }
        self.visible.take();
    }

    // Cache hierarchy rows across transform edits, selections, and frame updates.
    pub fn rows(&self) -> &[(usize, usize, bool)] {
        self.visible.get_or_init(|| self.flatten())
    }

    // Parent references may point forward in a .cgs. Don't assume node order or
    // recurse on a potentially deep chain. Core validates the graph before use.
    fn flatten(&self) -> Vec<(usize, usize, bool)> {
        let term = self.filter.trim().to_lowercase();
        if !term.is_empty() {
            return self
                .nodes
                .iter()
                .enumerate()
                .filter(|(_, n)| n.parent != -2)
                .filter(|(_, n)| {
                    n.name.to_lowercase().contains(&term)
                        || n.components
                            .iter()
                            .any(|c| c.to_lowercase().contains(&term))
                })
                .map(|(i, _)| (i, 0, false))
                .collect();
        }
        let root = self.nodes.len();
        let mut children = vec![Vec::new(); root + 2];
        for (index, node) in self.nodes.iter().enumerate() {
            if node.parent == -2 { continue; }
            let parent = if node.parent >= 0 {
                node.parent as usize
            } else if self.persistent_root(index) {
                root + 1
            } else {
                root
            };
            children[parent].push(index);
        }
        let mut stack = Vec::new();
        if !self.scene_folded(1) { stack.push((root, 0)); }
        if !self.scene_folded(0) { stack.push((root + 1, 0)); }
        let mut rows = vec![];
        while let Some((index, depth)) = stack.pop() {
            if index < root {
                rows.push((index, depth - 1, !children[index].is_empty()));
                if self.collapsed.contains(&index) {
                    continue;
                }
            }
            stack.extend(children[index].iter().rev().map(|&id| (id, depth + 1)));
        }
        rows
    }
}

// Intern each prefix once across both snapshots instead of cloning every
// ancestor name per node. Parents may follow their children in the file.
fn node_keys<'a>(nodes: &'a [Node], paths: &mut HashMap<(usize, &'a str, usize), usize>) -> Vec<usize> {
    let mut sibling_counts: HashMap<(i32, &str), usize> = HashMap::new();
    let mut ordinals = Vec::with_capacity(nodes.len());
    for node in nodes {
        let entry = sibling_counts
            .entry((node.parent, node.name.as_str()))
            .or_insert(0);
        ordinals.push(*entry);
        *entry += 1;
    }
    let mut keys = vec![0; nodes.len()];
    let mut path = Vec::new();
    for i in 0..nodes.len() {
        let mut cursor = i;
        let mut parent = loop {
            if cursor >= nodes.len() || keys[cursor] == usize::MAX { break 0; }
            if keys[cursor] != 0 { break keys[cursor]; }
            keys[cursor] = usize::MAX;
            path.push(cursor);
            cursor = nodes[cursor].parent as usize;
        };
        while let Some(index) = path.pop() {
            let next = paths.len() + 1;
            parent = *paths.entry((parent, &nodes[index].name, ordinals[index])).or_insert(next);
            keys[index] = parent;
        }
    }
    keys
}

#[cfg(test)]
mod tests {
    use super::*;
    fn scene() -> Document {
        let mut doc = Document::default();
        for parent in [2, -1, 1] {
            doc.nodes.push(Node {
                view_key: 0,
                name: String::new(),
                layer: 0,
                prefab: None,
                controller: None,
                animation_source: None,
                model_source: None,
                source: String::new(),
                parent,
                can_edit_anchors: false,
                components: vec![],
                properties: vec![],
                meshes: 0,
                mesh_tints: vec![],
                play_edits: vec![],
                triangles: 0,
                state: Transform {
                    values: [0.; 9],
                    enabled: true,
                },
            });
        }

        doc
    }
    #[test]
    fn layer_updates_are_atomic_and_preserve_unrelated_fields() {
        let mut doc = scene();
        doc.nodes[1].view_key = 15;
        doc.nodes[2].view_key = 20;
        doc.nodes[2].name = "保留名称".into();
        let first = serde_json::json!({"id": 2, "viewKey": 20, "layer": 31});
        for bad in [
            serde_json::json!({"id": 1, "viewKey": 14, "layer": 6}),
            serde_json::json!({"id": 3, "viewKey": 15, "layer": 6}),
            serde_json::json!({"id": 1, "viewKey": 15, "layer": 32}),
            serde_json::json!({"id": 1, "layer": 6}),
        ] {
            assert!(!doc.apply_layers(serde_json::json!([first, bad])));
            assert_eq!(doc.nodes[2].layer, 0);
        }
        assert!(doc.apply_layers(serde_json::json!([first, {"id": 1, "viewKey": 15, "layer": 6}])));
        assert_eq!((doc.nodes[2].layer, doc.nodes[1].layer), (31, 6));
        assert_eq!(doc.nodes[2].name, "保留名称");
        assert_eq!(doc.nodes[2].parent, 1);
    }

    #[test]
    fn state_updates_validate_identity_and_only_touch_supplied_fields() {
        let mut doc = scene();
        doc.nodes[1].view_key = 15;
        doc.nodes[2].view_key = 20;
        doc.nodes[2].state.values[0] = 42.;
        let first = serde_json::json!({"id": 2, "viewKey": 20, "enabled": false});
        let values = [1.,2.,3.,4.,5.,6.,7.,8.,9.];
        for bad in [
            serde_json::json!({"id": 1, "viewKey": 14, "values": values}),
            serde_json::json!({"id": 3, "viewKey": 15, "enabled": true}),
            serde_json::json!({"id": 1, "viewKey": 15, "values": [0]}),
            serde_json::json!({"id": 1, "viewKey": 15, "values": values, "enabled": true}),
            serde_json::json!({"id": 1, "viewKey": 15}),
        ] {
            assert!(!doc.apply_states(serde_json::json!([first, bad])));
            assert!(doc.nodes[2].state.enabled);
        }
        assert!(doc.apply_states(serde_json::json!([first, {"id": 1, "viewKey": 15, "values": values}])));
        assert_eq!(doc.nodes[1].state.values, values);
        assert!(doc.nodes[1].state.enabled);
        assert_eq!(doc.nodes[2].state.values[0], 42.);
        assert!(!doc.nodes[2].state.enabled);
        assert_eq!(doc.nodes[2].parent, 1);
    }

    #[test]
    fn boolean_edits_validate_every_component_before_mutating() {
        let mut doc = scene();
        for (id, count) in [(1, 1), (2, 2)] {
            let node = &mut doc.nodes[id];
            node.view_key = id as u64;
            for _ in 0..count {
                node.components.push("ColliderComponent".into());
                node.properties.push(serde_json::from_value(serde_json::json!({
                    "name":"ColliderComponent", "fields":[
                        {"name":"Trigger", "value":"False", "type":"bool", "caption":"触发器"},
                        {"name":"Bounce", "value":"1", "type":"float"}
                    ]
                })).unwrap());
            }
        }
        let batch = serde_json::json!({"component":"ColliderComponent","field":"Trigger","changes":[
            {"id":1,"viewKey":1,"slot":0,"value":true},
            {"id":2,"viewKey":2,"slot":1,"value":true}
        ]});
        for (key, wrong) in [("id",8),("viewKey",5),("slot",2)] {
            let mut invalid = batch.clone();
            invalid["changes"][1][key] = wrong.into();
            assert!(!doc.apply_flags(invalid));
            assert_eq!(doc.nodes[1].properties[0].fields[0].value, "False");
        }
        for (key, wrong) in [("field","Bounce"),("field","Missing"),("component","Other")] {
            let mut invalid = batch.clone();
            invalid[key] = wrong.into();
            assert!(!doc.apply_flags(invalid));
        }
        assert!(doc.apply_flags(batch));
        assert_eq!(doc.nodes[1].properties[0].fields[0].caption.as_deref(), Some("触发器"));
        assert_eq!(doc.nodes[1].properties[0].fields[0].value, "True");
        assert_eq!(doc.nodes[2].properties[0].fields[0].value, "False");
        assert_eq!(doc.nodes[2].properties[1].fields[0].value, "True");
    }

    #[test]
    fn project_layer_labels_keep_numeric_slots_and_fallback_for_standalone_scenes() {
        let mut doc: Document = serde_json::from_value(serde_json::json!({
            "nodes": [], "name": "", "device": "", "path": "", "id": 0,
            "layerLabels": ["0 · Default", "1 · 玩家"]
        })).unwrap();
        assert_eq!(doc.layer_name(1), Some("玩家"));
        assert_eq!(doc.layer_name(31), None);
        doc.layer_labels.clear();
        assert_eq!(doc.layer_name(0), Some("Default"));
        assert_eq!(doc.layer_name(1), None);
    }
    #[test]
    fn selection_follows_visible_order_and_ctrl_toggles() {
        let mut d = scene();
        d.select(1);
        d.extend(0, false, true);
        assert_eq!(d.ids(), [0, 1, 2]);
        d.extend(2, false, true);
        assert_eq!(d.ids(), [2, 1]);
        d.extend(1, true, false);
        assert_eq!(d.ids(), [2]);
        d.extend(0, true, false);
        assert_eq!(d.ids(), [0, 2]);
        d.select(2);
        assert!(d.group.is_empty());
    }
    #[test]
    fn hierarchy_supports_forward_links_and_reveals_selection() {
        let mut doc = scene();
        doc.toggle_branch(1);
        assert_eq!(doc.rows(), [(1, 0, true)]);
        doc.select(0);
        assert_eq!(doc.rows(), [(1, 0, true), (2, 1, true), (0, 2, false)]);
    }
    #[test]
    fn hierarchy_reuses_rows_until_a_branch_changes() {
        let mut doc = scene();
        let rows = doc.rows().as_ptr();

        doc.nodes[0].state.enabled = false;

        doc.select(0);
        assert_eq!(doc.rows().as_ptr(), rows);
        doc.toggle_branch(2);
        assert_eq!(doc.rows(), [(1, 0, true), (2, 1, true)]);
        doc.toggle_branch(2);
        assert_eq!(doc.rows().len(), 3);
    }
    #[test]
    fn search_matches_names_and_components_even_in_collapsed_branches() {
        let mut doc = scene();
        doc.nodes[0].name = "山门 02".to_string();
        doc.nodes[1].components.push("CameraController".to_string());
        doc.toggle_branch(1);
        doc.set_filter("山门".into());
        assert_eq!(doc.rows(), [(0, 0, false)]);
        doc.set_filter("camera".into());
        assert_eq!(doc.rows(), [(1, 0, false)]);
        doc.set_filter("".into());
        assert_eq!(doc.rows(), [(1, 0, true)]);
    }

    fn named_node(name: &str, parent: i32) -> Node {
        Node {
            view_key: 0,
            name: name.to_string(),
            layer: 0,
            prefab: None,
            controller: None,
            animation_source: None,
            model_source: None,
            source: String::new(),
            parent,
            can_edit_anchors: false,
            components: vec![],
            properties: vec![],
            meshes: 0,
            mesh_tints: vec![],
            play_edits: vec![],
            triangles: 0,
            state: Transform {
                values: [0.; 9],
                enabled: true,
            },
        }
    }

    #[test]
    fn source_links_follow_a_renamed_model_and_its_folder() {
        let mut doc = Document::default();
        doc.nodes = vec![named_node("A", -1), named_node("B", -1)];
        doc.nodes[0].model_source = Some("Assets/Art/Bot.cgmodel".into());
        doc.nodes[1].model_source = Some("Assets/Art2/Bot.cgmodel".into());
        doc.remap_model_sources("Assets/Art".as_ref(), "Assets/Characters".as_ref());
        doc.remap_model_sources(
            "Assets/Characters/Bot.cgmodel".as_ref(),
            "Assets/Characters/New.cgmodel".as_ref(),
        );
        assert_eq!(doc.nodes[0].model_source, Some("Assets/Characters/New.cgmodel".into()));
        assert_eq!(doc.nodes[1].model_source, Some("Assets/Art2/Bot.cgmodel".into()));
    }

    #[test]
    fn persistent_scene_groups_live_trees_and_restores_document_ids() {
        let mut doc = Document::default();
        doc.nodes = vec![
            named_node("Camera", -1),
            named_node("Old", -1),
            named_node("Child", 1),
            named_node("Keep", -1),
        ];
        let update = serde_json::from_value(serde_json::json!({
            "name":"Next", "revision":42, "id":4,
            "parents":[-1,-2,3,-1,-1], "persistent":[3,4],
            "extra":[{"name":"Hud","source":"","parent":-1,"meshes":0,"triangles":0,"components":[],
                "enabled":true,"values":[0,0,0,0,0,0,1,1,1]}]
        })).unwrap();
        doc.play_hierarchy(update);
        assert_eq!(doc.object_count(), 4);
        assert_eq!(doc.scene_name(), "Next");
        assert!(doc.runtime_only_selection());
        assert_eq!(doc.rows(), [(3,0,true),(2,1,false),(4,0,false),(0,0,false)]);
        assert_eq!(doc.scene_divider(), Some(3));
        doc.toggle_scene(0);
        assert_eq!(doc.rows(), [(0,0,false)]);
        assert_eq!(doc.scene_divider(), Some(0));
        doc.toggle_scene(1);
        assert!(doc.rows().is_empty());
        doc.set_filter("old".into());
        assert!(doc.rows().is_empty());
        doc.set_filter("child".into());
        assert_eq!(doc.rows(), [(2,0,false)]);
        assert_eq!(doc.scene_divider(), None);
        doc.set_filter(String::new());
        doc.select(2);
        doc.reveal_scene();
        assert_eq!(doc.rows(), [(3,0,true),(2,1,false),(4,0,false)]);
        doc.play_hierarchy(serde_json::from_value(serde_json::json!({"revision":0,"id":1})).unwrap());
        assert_eq!(doc.id, 1);
        assert_eq!(doc.nodes.len(), 4);
        assert_eq!(doc.scene_divider(), None);
        assert_eq!(doc.rows(), [(0,0,false),(1,0,true),(2,1,false),(3,0,false)]);
    }

    #[test]
    fn refreshed_values_preserve_edits_but_replaced_script_fields_do_not() {
        let probe = |value: i32| {
            let mut node = named_node("probe", -1);
            node.components.push("ScriptComponent".into());
            node.properties.push(serde_json::from_value(serde_json::json!({
                "name":"Probe", "fields":[{"name":"speed","type":"float","value":value}]
            })).unwrap());
            node
        };
        let before = probe(1);
        let mut after = probe(2);
        assert!(before.same_field(&after, 0, 0));
        after.properties[0].fields[0].name = "radius".into();
        assert!(!before.same_field(&after, 0, 0));
        after.properties.clear();
        assert!(!before.same_field(&after, 0, 0));
    }

    #[test]
    fn collapsed_identity_follows_reparent_and_never_steals_a_replacements_fold() {
        let node = |key, name, parent| {
            let mut n = named_node(name, parent);
            n.view_key = key;
            n
        };
        let mut doc = Document::default();
        doc.nodes = vec![node(1,"A",-1), node(2,"A",-1), node(3,"leaf",1), node(4,"other",-1)];
        doc.toggle_branch(1);
        doc.replace_nodes(vec![node(5,"A",-1), node(1,"A",-1), node(4,"other",-1),
            node(3,"leaf",4), node(2,"renamed",2)], 0);
        assert!(doc.is_collapsed(4) && !doc.is_collapsed(1));
        doc.replace_nodes(vec![node(5,"A",-1), node(1,"A",-1), node(4,"other",-1),
            node(3,"leaf",4), node(6,"renamed",2)], 0);
        assert!(!doc.is_collapsed(4));
        doc.toggle_branch(4);
        // Rebuilding all object identities falls back to the exact path.
        doc.replace_nodes(vec![node(12,"other",-1), node(11,"renamed",0),
            node(13,"leaf",1), node(14,"A",-1)], 3);
        assert!(doc.is_collapsed(1));
    }

    #[test]
    fn legacy_path_keys_handle_deep_forward_links_and_duplicate_siblings() {
        let mut nodes: Vec<_> = (0..5000).map(|i| named_node("node", i + 1)).collect();
        nodes[4999].parent = -1;
        nodes.push(named_node("node", 1));
        let mut paths = HashMap::new();
        let old = node_keys(&nodes, &mut paths);
        let new = node_keys(&nodes, &mut paths);
        assert_eq!(old, new);
        assert_ne!(old[0], old[5000]);
        assert_eq!(paths.len(), nodes.len());
    }

    #[test]
    fn collapsed_branches_survive_insertions_deletions_and_renames() {
        let mut doc = Document::default();
        doc.nodes = vec![
            named_node("Camera", -1),
            named_node("Temp", -1),
            named_node("Env", -1),
            named_node("Tree", 2),
            named_node("Props", -1),
            named_node("Crate", 4),
        ];
        doc.toggle_branch(2); // collapse Env
        doc.toggle_branch(4); // collapse Props
        assert!(doc.is_collapsed(2) && doc.is_collapsed(4));

        // Delete Temp (index 1) and insert NewObj at end -> Env shifts 2->1, Props shifts 4->3
        let next = vec![
            named_node("Camera", -1),
            named_node("Env", -1),
            named_node("Tree", 1),
            named_node("Props", -1),
            named_node("Crate", 3),
            named_node("NewObj", -1),
        ];
        doc.replace_nodes(next, 5);
        assert!(doc.is_collapsed(1));
        assert!(doc.is_collapsed(3));

        // Rename collapsed Env -> World (same length and parent)
        let renamed = vec![
            named_node("Camera", -1),
            named_node("World", -1),
            named_node("Tree", 1),
            named_node("Props", -1),
            named_node("Crate", 3),
            named_node("NewObj", -1),
        ];
        doc.replace_nodes(renamed, 5);
        assert!(doc.is_collapsed(1));
        assert!(doc.is_collapsed(3));

        // Incremental update_node preserves cached rows when structure didn't change
        let rows_ptr = doc.rows().as_ptr();
        let mut edited = named_node("NewObj", -1);
        edited.state.values[0] = 42.;
        doc.update_node(5, edited);
        assert_eq!(doc.nodes[5].state.values[0], 42.);
        assert_eq!(doc.rows().as_ptr(), rows_ptr);
    }
}
