use serde::Deserialize;
use std::{cell::OnceCell, collections::HashSet, path::PathBuf};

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
    #[serde(default)]
    pub caption: Option<String>,
    #[serde(default, rename = "optionLabels")]
    pub option_labels: Option<Vec<String>>,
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
}
#[derive(Deserialize)]
pub struct Node {
    pub name: String,
    #[serde(default)]
    pub prefab: Option<PathBuf>,
    pub parent: i32,
    #[serde(default, rename = "canEditAnchors")]
    pub can_edit_anchors: bool,
    pub source: String,
    pub triangles: u64,
    pub meshes: usize,
    pub components: Vec<String>,
    #[serde(default)]
    pub properties: Vec<ComponentInfo>,
    #[serde(flatten)]
    pub state: Transform,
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
    pub fn dirty(&self) -> bool {
        self.dirty
    }
    pub fn set_filter(&mut self, text: String) {
        if self.filter != text {
            self.filter = text;
            self.visible.take();
        }
    }
    pub fn replace_nodes(&mut self, nodes: Vec<Node>, selection: usize) {
        if self.nodes.len() != nodes.len() {
            self.collapsed.clear();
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
        let mut children = vec![Vec::new(); root + 1];
        for (index, node) in self.nodes.iter().enumerate() {
            let parent = usize::try_from(node.parent).unwrap_or(root);
            children[parent].push(index);
        }
        let mut stack = vec![(root, 0)];
        let mut rows = vec![];
        while let Some((index, depth)) = stack.pop() {
            if index != root {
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

#[cfg(test)]
mod tests {
    use super::*;
    fn scene() -> Document {
        let mut doc = Document::default();
        for parent in [2, -1, 1] {
            doc.nodes.push(Node {
                name: String::new(),
                prefab: None,
                source: String::new(),
                parent,
                can_edit_anchors: false,
                components: vec![],
                properties: vec![],
                meshes: 0,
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
}
