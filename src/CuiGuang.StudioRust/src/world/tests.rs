use super::*;

fn tools(mode: Mode) -> World {
    World {
        mode: Some(mode),
        ..Default::default()
    }
}

#[test]
fn edit_committed_line_imports_values_once_and_can_cancel_at_zero_points() {
    let mut world = tools(Mode::Spline);
    let state = |editing: i64, points: usize| {
        serde_json::from_value(json!({
            "kind":"worldState","mode":"spline","id":3,"lines":2,"points":points,
            "lineItems":[
                {"id":0,"tool":"road","width":4.25,"speed":3.0},
                {"id":1,"tool":"river","width":2.75,"speed":-2.25}
            ],
            "editingLine":editing
        }))
        .unwrap()
    };
    world.update_snapshot(state(-1, 0));
    assert!(!world.draft());
    for phase in ["editLine", "deleteLine"] {
        let packet = world
            .packet(phase, None, Modifiers::default(), 0., Some(1))
            .unwrap();
        assert_eq!(packet["id"], 1);
        assert_eq!(packet["phase"], phase);
    }
    world.update_snapshot(state(1, 4));
    assert_eq!(world.brush(Mode::Spline).0, "river");
    assert_eq!(world.value(Width), 2.75);
    assert_eq!(world.value(Speed), -2.25);
    world.nudge(Width, 3.);
    let edited = world.value(Width);
    world.update_snapshot(state(1, 0));
    assert!(world.draft());
    assert_eq!(world.value(Width), edited);
    world.update_snapshot(state(-1, 0));
    assert!(!world.draft());
    world.update_snapshot(state(0, 3));
    assert_eq!(world.brush(Mode::Spline).0, "road");
    assert_eq!(world.value(Width), 4.25);
}

#[test]
fn all_world_actions_use_the_bridge_vocabulary_and_numeric_limits() {
    let expected = [
        "raise lower smooth level turf sand stone snow",
        "fir grass erase",
        "road river fence patrol",
        "wall stairs room cabin erase",
    ];
    for (mode, names) in MODES.into_iter().zip(expected) {
        let mut tools = tools(mode);
        assert_eq!(mode.tools().len(), names.split_whitespace().count());
        for (i, key) in names.split_whitespace().enumerate() {
            tools.choose(mode, i);
            let options = tools
                .packet(
                    "begin",
                    Some([0.125, 0.75]),
                    Modifiers {
                        shift: true,
                        control: true,
                        ..Default::default()
                    },
                    0.25,
                    None,
                )
                .unwrap();
            assert_eq!(options["op"], "worldTool");
            assert_eq!(options["mode"], mode.key());
            assert_eq!(options["tool"], key);
            assert_eq!(options["x"], 0.125);
            assert_eq!(options["y"], 0.75);
            assert!(options["shift"] == true && options["ctrl"] == true && options["snap"] == 0.25);
            assert!(options["density"].is_u64() && options["steps"].is_u64());
            for &param in tools.parameters(mode) {
                let (lo, hi, _, initial) = param.limits(tools.profile());
                tools.nudge(param, 100000.);
                assert_eq!(tools.value(param), hi);
                tools.nudge(param, -100000.);
                assert_eq!(tools.value(param), lo);
                tools.reset(param);
                assert_eq!(tools.value(param), initial);
            }
        }
    }
    assert!(
        World::default()
            .packet("begin", Some([0., 0.]), Modifiers::default(), 0., None)
            .is_none()
    );
}

#[test]
fn paint_is_one_transaction_and_does_not_resume_after_leaving_the_view() {
    let mut world = tools(Mode::Terrain);
    let start = [0.5, 0.6];
    let next = [0.52, 0.6];
    assert_eq!(world.pointer(Pointer::Move(next)), None);
    assert_eq!(
        world.pointer(Pointer::Press(start)),
        Some(("begin", Some(start)))
    );
    assert_eq!(world.pointer(Pointer::Press(next)), None);
    assert_eq!(world.pointer(Pointer::Move(start)), None);
    assert_eq!(
        world.pointer(Pointer::Move(next)),
        Some(("drag", Some(next)))
    );
    world.choose(Mode::Terrain, 2);
    assert_eq!(world.brush(Mode::Terrain).0, "raise");
    assert_eq!(
        world.pointer(Pointer::Release(None)),
        Some(("end", Some(next)))
    );
    assert_eq!(world.pointer(Pointer::Move(start)), None);
    assert_eq!(world.pointer(Pointer::Release(Some(start))), None);
    world.pointer(Pointer::Press(start));
    assert_eq!(world.pointer(Pointer::Cancel), Some(("cancel", None)));
    assert_eq!(world.pointer(Pointer::Release(Some(next))), None);
}

#[test]
fn sliders_and_placements_are_mutually_exclusive() {
    let mut world = tools(Mode::Blocks);
    let rect = Bounds::new(gpui::point(px(100.), px(10.)), size(px(120.), px(24.)));
    world.start_track(Height, rect, px(140.));
    assert!(world.tracking());
    assert!(world.pointer(Pointer::Press([0.4, 0.2])).is_none());
    world.move_track(px(280.));
    assert_eq!(world.value(Height), 9.);
    world.track = None;
    world.pointer(Pointer::Press([0.4, 0.2]));
    world.start_track(Height, rect, px(100.));
    assert!(!world.tracking());
    assert_eq!(
        world.pointer(Pointer::Release(None)),
        Some(("cancel", None))
    );
    world.choose(Mode::Blocks, 3);
    assert!(world.value(Depth) >= 1.5);
    assert_eq!(world.value(Height), 2.5);
    world.choose(Mode::Blocks, 0);
    assert_eq!(world.value(Height), 9.);
}

#[test]
fn spline_draft_roots_and_independent_speed_settings() {
    let mut world = tools(Mode::Spline);
    world.snapshot = serde_json::from_value(json!({"kind":"worldState","mode":"spline","id":-1,
        "roots":[{"id":12,"name":"山谷"}],"points":2,"lines":3,"message":""}))
    .unwrap();
    assert!(world.draft());
    let selected = world
        .packet(
            "activate",
            None,
            Modifiers::default(),
            0.,
            Some(world.snapshot.roots[0].id),
        )
        .unwrap();
    assert_eq!(selected["id"], 12);
    assert!(selected.get("x").is_none());
    world.choose(Mode::Spline, 1);
    world.nudge(Speed, -20.);
    assert!(world.value(Speed) < 0.);
    world.choose(Mode::Spline, 3);
    assert!(world.value(Speed) > 0.);
    world.choose(Mode::Spline, 1);
    assert!(world.value(Speed) < 0.);
}
