use super::*;

#[derive(Clone, Copy)]
pub enum Tool {
    Brush,
    Erase,
    Rectangle,
    Fill,
    Connect,
    Previous,
    Next,
    PreviousLayer,
    NextLayer,
    PreviousRow,
    NextRow,
    Solid,
    Exit,
}

#[derive(Default)]
pub struct Brush {
    pub target: Option<usize>,
    pub tool: &'static str,
    pub layer: usize,
    pub tile: usize,
    pub connect: bool,
    pub points: Vec<[f32; 2]>,
}

pub fn limits(node: &document::Node) -> Option<(usize, usize, usize, i64)> {
    let map = node
        .properties
        .iter()
        .find(|c| c.name == "TilemapComponent")?;
    let number = |key: &str, fallback: i64| {
        map.fields
            .iter()
            .find(|p| p.name == key)
            .and_then(|p| p.value.as_i64().or_else(|| p.value.as_str()?.parse().ok()))
            .unwrap_or(fallback)
    };
    Some((
        number("AtlasColumns", 1).clamp(1, 4096) as usize,
        number("AtlasRows", 1).clamp(1, 4096) as usize,
        number("Layers", 1).clamp(1, 64) as usize,
        number("SolidLayer", -1),
    ))
}

impl Studio {
    pub fn exit_tiles(&mut self) {
        if self.session.tiles.target.take().is_some() {
            self.viewport.post(json!({"op":"tileCursor","id":-1}));
        }
        self.session.tiles.points.clear();
        self.session.tiles.tool = "";
    }

    pub fn tile_tool(&mut self, action: Tool) {
        use self::Tool::*;
        if matches!(action, Exit) {
            self.exit_tiles();
            return;
        }
        let Some((columns, rows, layers, solid)) = self.doc.nodes.get(self.doc.id).and_then(limits)
        else {
            return;
        };
        let s = &mut self.session.tiles;
        s.points.clear();
        s.target = Some(self.doc.id);
        if s.tool.is_empty() {
            s.tool = "brush";
        }
        match action {
            Brush => s.tool = "brush",
            Erase => s.tool = "erase",
            Rectangle => s.tool = "rect",
            Fill => s.tool = "fill",
            Connect => s.connect = !s.connect,
            Previous => s.tile = s.tile.saturating_sub(1),
            Next => s.tile += 1,
            PreviousRow => s.tile = s.tile.saturating_sub(columns),
            NextRow => s.tile += columns,
            PreviousLayer => s.layer = s.layer.saturating_sub(1),
            NextLayer => s.layer += 1,
            Solid => {
                if let Some(index) = self.doc.nodes[self.doc.id]
                    .components
                    .iter()
                    .position(|c| c == "TilemapComponent")
                {
                    let value = if solid == s.layer as i64 {
                        -1
                    } else {
                        s.layer as i64
                    };
                    self.request(json!({"op":"property","id":self.doc.id,"index":index,"name":"SolidLayer","value":value.to_string()}));
                }
                return;
            }
            Exit => unreachable!(),
        }
        s.tile = s.tile.min(columns * rows - 1);
        s.layer = s.layer.min(layers - 1);
        self.viewport
            .post(json!({"op":"tileCursor","id":self.doc.id}));
        self.status = "瓦片绘制   ·   左键拖动  /  Alt + 左键转动视角  /  Esc 退出".into();
    }

    fn tile_point(&self, p: Point<Pixels>) -> Option<[f32; 2]> {
        if self.session.tiles.target != Some(self.doc.id)
            || self.session.playing
            || self.session.game
            || !self.doc.group.is_empty()
            || self.loading
            || self.saving
            || self.session.busy
            || self.doc.nodes.get(self.doc.id).and_then(limits).is_none()
        {
            return None;
        }
        asset_menu::viewport_point(self.viewport.bounds.get(), p)
    }

    pub fn tile_press(&mut self, e: &gpui::MouseDownEvent) -> bool {
        if e.button != MouseButton::Left || e.modifiers.alt {
            return false;
        }
        let Some(p) = self.tile_point(e.position) else {
            return false;
        };
        self.session.tiles.points.clear();
        self.session.tiles.points.push(p);
        true
    }

    pub fn tile_motion(&mut self, e: &MouseMoveEvent) -> bool {
        if self.session.tiles.target.is_none() || self.drag.is_some() {
            return false;
        }
        if !self.session.tiles.points.is_empty() && e.pressed_button != Some(MouseButton::Left) {
            self.session.tiles.points.clear();
        }
        let Some(p) = self.tile_point(e.position) else {
            return false;
        };
        let s = &mut self.session.tiles;
        if !s.points.is_empty() && s.points.len() < 8191 && s.points.last() != Some(&p) {
            s.points.push(p);
        }
        self.viewport
            .post(json!({"op":"tileCursor","id":self.doc.id,"point":p,
            "start":s.points.first(),"tool":s.tool}));
        true
    }

    pub fn tile_release(&mut self, e: &gpui::MouseUpEvent) -> bool {
        if e.button != MouseButton::Left || self.session.tiles.points.is_empty() {
            return false;
        }
        let mut points = std::mem::take(&mut self.session.tiles.points);
        if let Some(p) = self.tile_point(e.position) {
            points.push(p);
            let s = &self.session.tiles;
            self.request(json!({"op":"paintTiles","id":self.doc.id,"samples":points,
                "layer":s.layer,"tile":s.tile,"tool":s.tool,"connect":s.connect}));
        } else {
            self.viewport
                .post(json!({"op":"tileCursor","id":self.doc.id}));
        }
        true
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn inspector_reads_map_settings_and_ignores_unrelated_components() {
        let node: document::Node = serde_json::from_value(json!({
            "name":"关卡", "parent":-1, "source":"", "triangles":0, "meshes":0,
            "components":["TilemapComponent"],"properties":[{"name":"TilemapComponent",
                "fields":[{"name":"AtlasColumns","value":8,"type":"int"},
                          {"name":"Layers","value":"3","type":"int"}]}],
            "values":[0,0,0,0,0,0,1,1,1],"enabled":true
        }))
        .unwrap();
        assert_eq!(limits(&node), Some((8, 1, 3, -1)));
    }
}
