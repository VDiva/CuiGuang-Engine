use super::*;

impl Studio {
    pub fn sync_pivot(&self) {
        self.viewport.post(json!({"op":"pivot", "center":self.session.center_pivot,
            "local":self.session.local_axes}));
    }

    pub fn set_visibility(&self, mode: &str, ids: Vec<usize>) {
        if self.inspector_ready() {
            self.post_object(json!({"op":"visibility", "mode":mode, "ids":ids, "play":self.session.playing}));
        }
    }

    pub fn place_shape(&mut self, shape: &'static str, point: Point<Pixels>, ctrl: bool, commit: bool) {
        let Some([x, y]) = asset_menu::viewport_point(self.viewport.bounds.get(), point).filter(|_| {
            self.has_frame && !self.loading && !self.saving && !self.session.busy && !self.viewport.over_preview(point)
                && !self.session.game && !self.session.playing && self.benchmark.is_none()
        }) else {
            self.cancel_placement();
            return;
        };
        let step = self.snap_steps(ctrl)[0];
        let op = if commit { "placeAsset" } else { "previewPlacement" };
        let message = json!({"op":op, "shape":shape, "x":x, "y":y, "snap":step});
        self.session.placing_asset = !commit;
        if commit {
            self.session.place_kind = None;
            self.session.selected_asset = None;
            self.request(message);
        } else {
            self.viewport.post(message);
        }
    }

    pub fn abort_gesture(&mut self) {
        if let Some(drag) = self.session.gesture.take()
            && drag.changed && drag.ui.is_none()
        {
            self.viewport.post(if drag.handle == handles::Hit::Miss {
                json!({"op":"marquee","cancel":true})
            } else {
                json!({"op":"transformDrag","end":"cancel"})
            });
        }
    }

    pub fn box_select(&self, start: Point<Pixels>, end: Point<Pixels>, done: bool, m: gpui::Modifiers) {
        let b = self.viewport.bounds.get();
        if b.size.width <= px(0.) || b.size.height <= px(0.) { return; }
        let relative = |p| {
            let d: Point<Pixels> = p - b.origin;
            [(d.x / b.size.width).clamp(0.,1.), (d.y / b.size.height).clamp(0.,1.)]
        };
        let [x,y] = relative(start);
        let [x2,y2] = relative(end);
        self.viewport.post(json!({"op":"marquee","x":x,"y":y,"x2":x2,"y2":y2,
            "ctrl":m.control,"shift":m.shift,"done":done}));
    }

    pub fn set_axis_value(&mut self, axis: usize, value: f32, record: bool) {
        let ids = self.doc.ids();
        if !value.is_finite() || (!self.session.playing
            && !ids.iter().any(|&i| self.doc.nodes[i].state.values[axis] != value)) {
            return;
        }
        for &i in &ids {
            self.doc.nodes[i].state.values[axis] = value;
        }
        // During play, a script or physics may have changed the other axes
        // since we read this transform. Only write the axis being edited.
        if ids.len() == 1 && !self.session.playing {
            self.sync(record);
        } else {
            self.doc.dirty |= !self.session.playing;
            let state = self.doc.nodes[self.doc.id].state;
            self.post_object(json!({"op":"edit","id":self.doc.id,"ids":ids,"field":axis,
                "values":state.values,"enabled":state.enabled,"record":record,"play":self.session.playing}));
        }
    }
}

impl Document {
    // Component order can differ between objects. Use type, script class and
    // occurrence, matching the bridge even when an object repeats a component.
    fn peers(&self, slot: usize) -> impl Iterator<Item = Option<&document::ComponentInfo>> {
        let current = &self.nodes[self.id];
        let component = &current.components[slot];
        let name = current.properties.get(slot).map(|c| &c.name);
        let ordinal = current.components[..slot].iter().enumerate().filter(|(i,c)| {
            *c == component && current.properties.get(*i).map(|p| &p.name) == name
        }).count();
        self.group.iter().map(move |&id| {
            let node = &self.nodes[id];
            node.components.iter().zip(&node.properties)
                .filter(|(c, p)| *c == component && Some(&p.name) == name)
                .nth(ordinal).map(|(_,p)| p)
        })
    }

    pub fn shared_component(&self, slot: usize) -> bool {
        self.peers(slot).all(|p| p.is_some())
    }

    pub fn mixed(&self, slot: usize, field: &document::Property) -> Option<bool> {
        let mut mixed = false;
        for peer in self.peers(slot) {
            let prop = peer?.fields.iter().find(|p| p.name == field.name && p.kind == field.kind)?;
            mixed |= prop.value != field.value;
        }
        Some(mixed)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn batch_properties_match_class_and_occurrence_not_slot() {
        let node = |names: &[&str], values: &[i32]| {
            let props: Vec<_> = names.iter().zip(values).map(|(name,value)| {
                json!({"name":name, "fields":[{"name":"speed","value":value,"type":"float"}]})
            }).collect();
            serde_json::from_value(json!({"name":"n","source":"", "parent":-1, "triangles":0,
                "meshes":0,"components":vec!["ScriptComponent";names.len()], "properties":props,
                "enabled":true, "values":[0,0,0,0,0,0,1,1,1]})).unwrap()
        };
        let mut doc = Document::default();
        doc.nodes = vec![node(&["Spin","Spin"], &[1,2]), node(&["Other","Spin","Spin"], &[9,1,7])];
        doc.group.extend([0,1]);
        assert_eq!(doc.mixed(0,&doc.nodes[0].properties[0].fields[0]), Some(false));
        assert_eq!(doc.mixed(1,&doc.nodes[0].properties[1].fields[0]), Some(true));
        doc.nodes[1].properties.pop();
        assert!(!doc.shared_component(1));
        assert_eq!(doc.mixed(1,&doc.nodes[0].properties[1].fields[0]), None);
    }
}
