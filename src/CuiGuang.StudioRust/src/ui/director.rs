//! Scene authoring sidebar. A lamp is addressed by stable view key + component slot.
//! The bridge validates the edit revision and owns all undoable mutations.
use super::*;
use serde::Deserialize;

#[derive(Deserialize)]
struct Lamp {
    key: u64,
    slot: u64,
    name: String,
    group: String,
    kind: String,
    enabled: bool,
    active: bool,
    intensity: f32,
    shadows: bool,
    faces: usize,
    #[serde(default)]
    channels: u8,
}

#[derive(Deserialize)]
struct Shot {
    seconds: f32,
    title: String,
    lens: String,
}

#[derive(Deserialize)]
struct Member {
    key: u64,
    locked: bool,
}

#[derive(Deserialize)]
struct Rule {
    key: u64,
    title: String,
    seed: i32,
    count: usize,
    members: Vec<Member>,
}

#[derive(Deserialize)]
struct Spline {
    key: u64,
    index: u64,
    title: String,
}

#[derive(Default, Deserialize)]
#[serde(default)]
pub(crate) struct Page {
    revision: i64,
    lamps: Vec<Lamp>,
    paths: Vec<Spline>,
    looks: [String; 2],
    sun: f32,
    solo: bool,
    message: String,
    shots: Vec<Shot>,
    variants: Vec<String>,
    jobs: Vec<String>,
    rules: Vec<Rule>,
    rendering: bool,
    #[serde(rename = "renderStatus")]
    render_status: String,
}

pub(crate) struct Director {
    pub open: bool,
    tab: usize,
    page: Page,
    group: Option<String>,
    pool: Vec<[u64; 2]>,
    exclude: Vec<u64>,
    center: Option<u64>,
    path: Option<[u64; 2]>,
    params: [i32; 5],
    ground: bool,
    rotate: bool,
    pub(crate) name: String,
    movie: [i32; 9],
    resolution: usize,
}

impl Default for Director {
    fn default() -> Self {
        Self {
            open: false,
            tab: 0,
            page: Page::default(),
            group: None,
            pool: Vec::new(),
            exclude: Vec::new(),
            center: None,
            path: None,
            params: [12, 73, 5, 40, 10],
            ground: true,
            rotate: true,
            name: "雨夜".to_string(),
            movie: [0, 0, 0, 89, 30, 30, 8, 1, 1],
            resolution: 1,
        }
    }
}

impl Director {
    pub(crate) fn update(&mut self, page: Page) {
        if self
            .group
            .as_ref()
            .is_some_and(|g| !page.lamps.iter().any(|l| l.group == *g))
        {
            self.group = None;
        }
        self.page = page;
    }

    fn included(&self, lamp: &Lamp) -> bool {
        self.group.as_ref().is_none_or(|g| lamp.group == *g)
    }

    fn scatter(&self, fallback: u64) -> Value {
        json!({"action":"scatter", "sources":self.pool, "center":self.center.unwrap_or(fallback),
            "exclude":self.exclude, "count":self.params[0],"seed":self.params[1],
            "spacing":self.params[2] as f32*0.1,"radius":self.params[3] as f32*0.1,
            "variation":self.params[4] as f32*0.01,"path":self.path,
            "ground":self.ground, "rotate":self.rotate})
    }

    fn job(&self) -> Value {
        let [_, _, start, end, fps, physics, history, samples, retries] = self.movie;
        let [width, height] = SIZES[self.resolution];
        json!({"action":"queueShot", "job": {
            "Start":start, "End":end, "Fps":fps, "PhysicsWarmup":physics, "HistoryWarmup":history,
            "Width":width, "Height":height, "Samples":samples, "Retries":retries
        }})
    }
}

const SIZES: [[i32; 2]; 4] = [[1280, 720], [1920, 1080], [2560, 1440], [3840, 2160]];

fn chip(
    id: impl Into<String>,
    caption: impl Into<String>,
    selected: bool,
    cx: &mut Context<Studio>,
    on_click: impl Fn(&mut Studio, &mut Window) + 'static,
) -> impl IntoElement {
    row()
        .id(gpui::SharedString::from(id.into()))
        .min_w_0()
        .h(px(25.))
        .px(px(7.))
        .gap(px(3.))
        .justify_center()
        .cursor_pointer()
        .rounded(px(3.))
        .bg(rgb(if selected { CURRENT } else { HEAD }))
        .hover(|v| v.bg(rgb(HOVER)))
        .child(label(caption, if selected { TEXT } else { SOFT }).truncate())
        .on_click(cx.listener(move |studio, _, w, cx| {
            if studio.inspector_ready() && !studio.session.playing {
                on_click(studio, w);
                cx.notify();
            }
        }))
}

fn note(text: impl Into<String>) -> Div {
    div()
        .text_size(px(12.))
        .text_color(rgb(MUTED))
        .child(text.into())
}
fn line() -> Div {
    row().gap(px(4.)).flex_none()
}

impl Studio {
    pub(crate) fn refresh_director(&self) {
        self.viewport
            .post(json!({"op":"sceneDirector","action":"refresh"}));
    }

    pub(crate) fn toggle_director(&mut self) {
        if self.session.director.open {
            self.session.director.open = false;
            return;
        }
        self.cancel_inspector_input();
        self.exit_tiles();
        self.dismiss_media();
        self.wide = false;
        self.session.director.open = true;
        self.direct(json!({"action":"refresh"}));
    }

    fn direct(&mut self, mut data: Value) {
        data["op"] = json!("sceneDirector");
        data["revision"] = json!(self.session.director.page.revision);
        self.request(data);
    }

    pub(crate) fn director_panel(&self, cx: &mut Context<Self>) -> Div {
        let d = &self.session.director;
        let title = row()
            .h(px(30.))
            .flex_none()
            .bg(rgb(BLACK))
            .child(panel_title(
                "layers",
                "布景与灯光",
                layout::Panel::Details,
                cx,
            ))
            .child(div().flex_1())
            .child(chip("director-refresh", "刷新", false, cx, |s, _| {
                s.direct(json!({"action":"refresh"}))
            }))
            .child(chip("director-close", "返回细节", false, cx, |s, _| {
                s.toggle_director()
            }));
        let mut tabs = line().h(px(36.)).px(px(6.));
        for (i, text) in ["灯光", "变体", "散布", "镜头输出"].into_iter().enumerate() {
            tabs = tabs.child(chip(
                format!("director-tab-{i}"),
                text,
                d.tab == i,
                cx,
                move |s, _| s.session.director.tab = i,
            ));
        }
        let body = match d.tab {
            1 => self.looks_panel(cx),
            2 => self.scatter_panel(cx),
            3 => self.movies_panel(cx),
            _ => self.lamps_panel(cx),
        };
        column()
            .flex_1()
            .min_h_0()
            .bg(rgb(PANEL))
            .child(title)
            .child(tabs)
            .when(!d.page.message.is_empty(), |p| {
                p.child(
                    div()
                        .px_2()
                        .py_1()
                        .bg(rgb(BLACK))
                        .text_color(rgb(GREEN))
                        .child(d.page.message.clone()),
                )
            })
            .child(
                column()
                    .id(("director-tab", d.tab))
                    .flex_1()
                    .min_h_0()
                    .overflow_y_scroll()
                    .child(body.px(px(8.)).gap(px(6.)).pb(px(15.)).flex_none()),
            )
    }

    fn lamps_panel(&self, cx: &mut Context<Self>) -> Div {
        let d = &self.session.director;
        let lamps = &d.page.lamps;
        let included = lamps.iter().filter(|l| d.included(l)).collect::<Vec<_>>();
        let count = lamps.iter().filter(|l| l.active && l.enabled).count();
        let faces = lamps.iter().map(|l| l.faces).sum::<usize>();
        let mut body = column()
            .child(
                line()
                    .child(label(format!("主光  {:.2}", d.page.sun), TEXT).flex_1())
                    .child(chip("sun-dim", "×0.8", false, cx, |s, _| {
                        s.direct(json!({"action":"sunDown"}))
                    }))
                    .child(chip("sun-bright", "×1.25", false, cx, |s, _| {
                        s.direct(json!({"action":"sunUp"}))
                    })),
            )
            .child(label(
                format!("局部灯  {count} / {}    请求阴影面  {faces}", lamps.len()),
                SOFT,
            ))
            .child(chip(
                "mix-group",
                format!("{}    ▾", d.group.as_deref().unwrap_or("全部局部灯")),
                true,
                cx,
                |s, w| {
                    let d = &mut s.session.director;
                    let mut groups = d
                        .page
                        .lamps
                        .iter()
                        .map(|l| l.group.clone())
                        .collect::<Vec<_>>();
                    groups.sort();
                    groups.dedup();
                    let captions = groups
                        .iter()
                        .map(|g| g.replace('&', "&&"))
                        .collect::<Vec<_>>();
                    if let Some(index) = commands::choose(
                        std::iter::once("全部局部灯").chain(captions.iter().map(String::as_str)),
                        w,
                    ) {
                        d.group = index.checked_sub(1).and_then(|i| groups.get(i).cloned());
                    }
                },
            ));
        if !included.is_empty() {
            for buttons in [
                &[
                    ("enable", "全开"),
                    ("disable", "全关"),
                    ("solo", "独显组"),
                    ("unsolo", "还原"),
                ][..],
                &[
                    ("dim", "×0.8"),
                    ("brighten", "×1.25"),
                    ("shadowOn", "开投影"),
                    ("shadowOff", "关投影"),
                ][..],
            ] {
                let mut controls = line();
                for &(action, name) in buttons {
                    if action == "unsolo" && !d.page.solo {
                        continue;
                    }
                    controls = controls.child(chip(
                        format!("mix-{action}"),
                        name,
                        action == "unsolo",
                        cx,
                        move |s, _| {
                            let d = &s.session.director;
                            let ids = d
                                .page
                                .lamps
                                .iter()
                                .filter(|l| d.included(l))
                                .map(|l| [l.key, l.slot])
                                .collect::<Vec<_>>();
                            if !ids.is_empty() {
                                s.direct(json!({"action":action,"targets":ids}));
                            }
                        },
                    ));
                }
                body = body.child(controls);
            }
        }
        body = body.child(note(
            "优先使用灯组名称，其次取父对象或「月光 · 窗边」的前缀。独显会改动灯的开关，保留主光。",
        ));
        for lamp in included {
            let key = lamp.key;
            let id = [key, lamp.slot];
            let active = lamp.enabled;
            let shadow = lamp.shadows;
            let status = if lamp.active { "" } else { "  对象未启用" };
            body=body.child(column().gap(px(3.)).p(px(5.)).bg(rgb(BLACK)).rounded(px(3.))
                .child(line().child(label(lamp.name.clone(),if active && lamp.active {GOLD}else{MUTED}).flex_1().truncate())
                    .child(chip(format!("affected-{}-{}",key,id[1]),format!("受光 {:03b}",lamp.channels),false,cx,move|s,_|{
                        s.direct(json!({"action":"affected","key":key,"slot":id[1]}));
                    }))
                    .child(chip(format!("mix-pick-{}-{}",key,id[1]),"细节",false,cx,move|s,_|{
                        if let Some(i)=s.doc.nodes.iter().position(|n|n.view_key==key) {
                            s.session.director.open=false;
                            s.select(i);
                        }
                    })))
                .child(line()
                    .child(label(format!("{}  {:.2}{}",lamp.kind,lamp.intensity,status),SOFT).text_size(px(12.)).truncate().flex_1())
                    .child(chip(format!("mix-enable-{}-{}",key,id[1]),if active {"开"}else{"关"},active,cx,move|s,_|{
                        s.direct(json!({"action":if active{"disable"}else{"enable"},"targets":[id]}));
                    }))
                    .child(chip(format!("mix-shade-{}-{}",key,id[1]),"影",shadow,cx,move|s,_|{
                        s.direct(json!({"action":if shadow{"shadowOff"}else{"shadowOn"},"targets":[id]}));
                    }))
                    .child(chip(format!("mix-solo-{}-{}",key,id[1]),"独显",false,cx,move|s,_|{
                        s.direct(json!({"action":"solo","targets":[id]}));
                    }))));
        }
        body
    }

    fn looks_panel(&self, cx: &mut Context<Self>) -> Div {
        let d = &self.session.director;
        let mut body = column()
            .child(label("关卡变体 · 随场景保存", GOLD))
            .child(
                line()
                    .child(
                        row()
                            .id("variant-name")
                            .min_w_0()
                            .flex_1()
                            .px_1()
                            .h(px(26.))
                            .bg(rgb(BLACK))
                            .cursor_text()
                            .child(if self.editing(Field::VariantName) {
                                self.editor_field(cx)
                            } else {
                                label(&d.name, TEXT).truncate()
                            })
                            .on_mouse_down(
                                MouseButton::Left,
                                cx.listener(|s, _, _, cx| {
                                    s.begin_text(
                                        Field::VariantName,
                                        s.session.director.name.clone(),
                                    );
                                    cx.notify();
                                }),
                            ),
                    )
                    .child(chip("variant-new", "保存当前", true, cx, |s, _| {
                        s.direct(json!({"action":"saveVariant","name":s.session.director.name}));
                    })),
            )
            .child(note(
                "单击名称编辑，按 Enter 确认。可保存当前场景或下方 A/B 快照。",
            ));
        for (i, name) in d.page.variants.iter().enumerate() {
            let mut card = line().child(label(name, TEXT).flex_1().truncate());
            for (action, title) in [
                ("compareVariant", "差异"),
                ("applyVariant", "切换"),
                ("deleteVariant", "×"),
            ] {
                let name = name.clone();
                card = card.child(chip(
                    format!("variant-{action}-{i}"),
                    title,
                    false,
                    cx,
                    move |s, w| {
                        if action != "deleteVariant"
                            || commands::confirm(w, &format!("删除变体「{name}」？"))
                        {
                            s.direct(json!({"action":action,"name":name}));
                        }
                    },
                ));
            }
            body = body.child(card);
        }
        body = body.child(label("临时布景 A/B", GOLD)).child(note(
            "快照保留在当前编辑会话。切换场景或重启后清空。恢复只修改仍存在的对象和组件。",
        ));
        for (slot, title) in ["A", "B"].into_iter().enumerate() {
            let stamp = &d.page.looks[slot];
            let occupied = !stamp.is_empty();
            let mut card = column()
                .p(px(8.))
                .rounded(px(4.))
                .gap(px(6.))
                .bg(rgb(BLACK))
                .child(
                    line()
                        .child(
                            label(
                                format!("布景 {title}    {stamp}"),
                                if occupied { GOLD } else { SOFT },
                            )
                            .flex_1(),
                        )
                        .child(chip(
                            format!("store-{slot}"),
                            if occupied {
                                "重新记录"
                            } else {
                                "记录当前"
                            },
                            false,
                            cx,
                            move |s, w| {
                                if !occupied
                                    || commands::confirm(
                                        w,
                                        &format!("覆盖布景 {title} 的临时记录？"),
                                    )
                                {
                                    s.direct(json!({"action":"capture","slot":slot}));
                                }
                            },
                        )),
                );
            if occupied {
                let mut scopes = line();
                for (scope, label) in [
                    ("lights", "灯光"),
                    ("camera", "机位"),
                    ("weather", "天气与曝光"),
                    ("materials", "材质"),
                ] {
                    scopes = scopes.child(chip(
                        format!("restore-{slot}-{scope}"),
                        label,
                        false,
                        cx,
                        move |s, _| {
                            s.direct(json!({"action":"restore","slot":slot,"scope":scope}));
                        },
                    ));
                }
                card = card.child(scopes)
                .child(chip(format!("variant-save-{slot}"),format!("将 {title} 存为「{}」",d.name),false,cx,move|s,_|{
                    s.direct(json!({"action":"saveVariant","name":s.session.director.name,"slot":slot}));
                }))
                .child(chip(
                    format!("restore-all-{slot}"),
                    format!("恢复 {title} 全部布景"),
                    true,
                    cx,
                    move |s, _| {
                        s.direct(json!({"action":"restore","slot":slot,"scope":"all"}));
                    },
                ));
            }
            body = body.child(card);
        }
        body.child(note(
            "点分类名仅恢复该类设置。机位使用场景摄像机，视口导航保持不变。按 Ctrl+Z 撤销恢复。",
        ))
    }

    fn scatter_panel(&self, cx: &mut Context<Self>) -> Div {
        let d = &self.session.director;
        let find = |key: u64| {
            self.doc
                .nodes
                .iter()
                .find(|n| n.view_key == key)
                .map(|n| n.name.as_str())
                .unwrap_or("对象已删除")
        };
        let mut body = column()
            .child(note(
                "在大纲中选择模型或预制体实例，加入样本。数字表示抽取权重。",
            ))
            .child(
                line()
                    .child(chip("pool-add", "加入所选", true, cx, |s, _| {
                        for id in s.doc.ids() {
                            if let Some(n) = s.doc.nodes.get(id) {
                                let pool = &mut s.session.director.pool;
                                if pool.len() < 32 && !pool.iter().any(|row| row[0] == n.view_key) {
                                    pool.push([n.view_key, 1]);
                                }
                            }
                        }
                    }))
                    .child(chip("pool-clear", "清空样本", false, cx, |s, _| {
                        s.session.director.pool.clear()
                    })),
            );
        for (index, [key, weight]) in d.pool.iter().copied().enumerate() {
            body = body.child(
                line()
                    .child(label(find(key), TEXT).flex_1().truncate())
                    .child(chip(
                        format!("weight-{key}"),
                        format!("权重 {weight}"),
                        false,
                        cx,
                        move |s, w| {
                            if let Some(i) =
                                commands::choose(["1", "2", "3", "5", "10", "20"].into_iter(), w)
                            {
                                s.session.director.pool[index][1] = [1, 2, 3, 5, 10, 20][i];
                            }
                        },
                    ))
                    .child(chip(
                        format!("remove-{key}"),
                        "移除",
                        false,
                        cx,
                        move |s, _| {
                            s.session.director.pool.remove(index);
                        },
                    )),
            );
        }
        let center = d.center.map(find).unwrap_or("当前所选");
        let path = d.path.map(|id| {
            d.page
                .paths
                .iter()
                .find(|p| [p.key, p.index] == id)
                .map(|p| p.title.as_str())
                .unwrap_or("样条已移除")
        });
        body = body.child(chip(
            "scatter-shape",
            format!("{}    ▾", path.unwrap_or("圆形区域")),
            true,
            cx,
            |s, w| {
                let d = &mut s.session.director;
                let titles = d
                    .page
                    .paths
                    .iter()
                    .map(|p| p.title.replace('&', "&&"))
                    .collect::<Vec<_>>();
                if let Some(index) = commands::choose(
                    std::iter::once("圆形区域").chain(titles.iter().map(String::as_str)),
                    w,
                ) {
                    d.path = index
                        .checked_sub(1)
                        .and_then(|i| d.page.paths.get(i))
                        .map(|p| [p.key, p.index]);
                }
            },
        ));
        if path.is_none() {
            body = body.child(
                line()
                    .child(label(format!("中心  {center}"), SOFT).truncate().flex_1())
                    .child(chip("set-center", "用所选", false, cx, |s, _| {
                        s.session.director.center = s.doc.nodes.get(s.doc.id).map(|n| n.view_key)
                    }))
                    .child(chip("clear-center", "清除", false, cx, |s, _| {
                        s.session.director.center = None
                    })),
            );
        }
        body = body.child(
            line()
                .child(label(format!("禁放区  {}", d.exclude.len()), SOFT).flex_1())
                .child(chip("exclude", "用所选", false, cx, |s, _| {
                    s.session.director.exclude = s
                        .doc
                        .ids()
                        .iter()
                        .filter_map(|&id| s.doc.nodes.get(id).map(|n| n.view_key))
                        .collect();
                }))
                .child(chip("unexclude", "清除", false, cx, |s, _| {
                    s.session.director.exclude.clear()
                })),
        );
        for (i, (name, min, max, step)) in [
            ("数量上限", 1, 256, 1),
            ("随机种子", 0, 999999, 1),
            ("间距", 1, 500, 1),
            ("半径", 1, 2000, 1),
            ("缩放变化", 0, 90, 5),
        ]
        .into_iter()
        .enumerate()
        {
            if i == 3 && path.is_some() {
                continue;
            }
            let n = d.params[i];
            let display = match i {
                2 | 3 => format!("{:.1} m", n as f32 / 10.),
                4 => format!("±{n}%"),
                _ => n.to_string(),
            };
            let mut controls = line()
                .child(label(name, SOFT).flex_1())
                .child(label(display, TEXT));
            for (k, delta) in [-10, -1, 1, 10].into_iter().enumerate() {
                controls = controls.child(chip(
                    format!("scatter-adjust-{i}-{k}"),
                    ["−−", "−", "+", "++"][k],
                    false,
                    cx,
                    move |s, _| {
                        let v = &mut s.session.director.params[i];
                        *v = (*v + delta * step).clamp(min, max);
                    },
                ));
            }
            body = body.child(controls);
        }
        body = body.child(
            line()
                .child(chip(
                    "scatter-ground",
                    "向下贴地",
                    d.ground,
                    cx,
                    |s, _| s.session.director.ground ^= true,
                ))
                .child(chip(
                    "scatter-align",
                    if path.is_some() {
                        "沿切线旋转"
                    } else {
                        "随机朝向"
                    },
                    d.rotate,
                    cx,
                    |s, _| s.session.director.rotate ^= true,
                )),
        );
        if !d.pool.is_empty() {
            body = body.child(chip(
                "scatter-commit",
                "生成一组实例",
                true,
                cx,
                |s, _| {
                    if let Some(n) = s.doc.nodes.get(s.doc.id) {
                        s.direct(s.session.director.scatter(n.view_key));
                    }
                },
            ));
        }
        body=body.child(note("样条取自世界草图。贴地从落点上方 1 米向下检测。按样本实际占地避让。Ctrl+Z 撤销整组。"))
            .child(label("已保存规则",GOLD));
        let selected = self.doc.nodes.get(self.doc.id).map(|n| n.view_key);
        for r in &d.page.rules {
            let group = r.key;
            let mut controls = line().child(chip(
                format!("rule-{group}"),
                "重新生成",
                true,
                cx,
                move |s, _| {
                    s.direct(json!({"action":"regenerate","group":group}));
                },
            ));
            if !d.pool.is_empty() {
                controls = controls.child(chip(
                    format!("rewrite-{group}"),
                    "用面板参数",
                    false,
                    cx,
                    move |s, w| {
                        if commands::confirm(w, "用当前样本与参数重建此组？已锁定实例将保留。")
                        {
                            if let Some(n) = s.doc.nodes.get(s.doc.id) {
                                let mut msg = s.session.director.scatter(n.view_key);
                                msg["action"] = json!("regenerate");
                                msg["group"] = json!(group);
                                s.direct(msg);
                            }
                        }
                    },
                ));
            }
            if let Some(m) = r.members.iter().find(|m| Some(m.key) == selected) {
                controls = controls.child(chip(
                    format!("lock-{group}"),
                    if m.locked { "解锁" } else { "锁定" },
                    m.locked,
                    cx,
                    move |s, _| {
                        s.direct(json!({"action":"lockInstance","group":group}));
                    },
                ));
            }
            body = body
                .child(
                    label(
                        format!("{} · {} 个 · 种子 {}", r.title, r.count, r.seed),
                        TEXT,
                    )
                    .truncate(),
                )
                .child(controls);
        }
        body.child(note(
            "选中生成组的直接子对象即可锁定。手动移动后先锁定，再更新样条和规则。",
        ))
    }

    fn movies_panel(&self, cx: &mut Context<Self>) -> Div {
        let d = &self.session.director;
        let [frame, blend, _, _, fps, _, _, _, _] = d.movie;
        let seconds = frame as f32 / fps as f32;
        let mut body = column().child(label("镜头切换轨", GOLD)).child(note(
            "在大纲选取摄像机。连续记录同一机位会插值镜头参数，切换机位时按转场帧数混合。",
        ));
        for (i, (title, min, max)) in [
            ("当前帧", 0, 216000),
            ("转场帧数", 0, 3600),
            ("首帧", 0, 216000),
            ("尾帧（含）", 0, 216000),
            ("帧率", 1, 120),
            ("物理预热帧", 0, 3600),
            ("时序预热帧", 0, 256),
            ("每帧采样", 1, 16),
            ("失败重试", 0, 5),
        ]
        .into_iter()
        .enumerate()
        {
            if i == 2 {
                body=body.child(line().child(chip("shot-key","记录所选机位",true,cx,move|s,w|{
                    if !s.session.director.page.shots.iter().any(|k|(k.seconds-seconds).abs()<0.00001)
                        || commands::confirm(w,"覆盖此时刻的镜头关键帧？"){
                        s.direct(json!({"action":"shotKey","seconds":seconds,"blend":blend as f32/fps as f32}));
                    }
                })).child(chip("shot-preview",format!("预览 {seconds:.2}s"),false,cx,move|s,_|{
                    s.direct(json!({"action":"previewShot","seconds":seconds}));
                })));
                for (index, key) in d.page.shots.iter().enumerate() {
                    let time = key.seconds;
                    body = body
                        .child(
                            line()
                                .child(label(&key.title, TEXT).flex_1().truncate())
                                .child(chip(
                                    format!("goto-shot-{index}"),
                                    "定位",
                                    false,
                                    cx,
                                    move |s, _| {
                                        s.session.director.movie[0] =
                                            (time * fps as f32).round() as i32;
                                        s.direct(json!({"action":"previewShot","seconds":time}));
                                    },
                                ))
                                .child(chip(
                                    format!("delete-shot-{index}"),
                                    "×",
                                    false,
                                    cx,
                                    move |s, _| {
                                        s.direct(json!({"action":"deleteShot","index":index}));
                                    },
                                )),
                        )
                        .child(note(&key.lens));
                }
                body = body.child(label("PNG 序列 · 镜头任务", GOLD));
            }
            let mut controls = line()
                .child(label(title, SOFT).flex_1())
                .child(label(d.movie[i].to_string(), TEXT));
            for (k, delta) in [-10, -1, 1, 10].into_iter().enumerate() {
                controls = controls.child(chip(
                    format!("movie-{i}-{k}"),
                    ["−−", "−", "+", "++"][k],
                    false,
                    cx,
                    move |s, _| {
                        let v = &mut s.session.director.movie[i];
                        *v = (*v + delta).clamp(min, max);
                    },
                ));
            }
            body = body.child(controls);
        }
        let [width, height] = SIZES[d.resolution];
        body = body.child(
            line()
                .child(chip(
                    "movie-size",
                    format!("{width} × {height} ▾"),
                    false,
                    cx,
                    |s, w| {
                        if let Some(i) = commands::choose(
                            ["1280 × 720", "1920 × 1080", "2560 × 1440", "3840 × 2160"].into_iter(),
                            w,
                        ) {
                            s.session.director.resolution = i;
                        }
                    },
                ))
                .child(chip("movie-add", "加入队列", true, cx, |s, _| {
                    s.direct(s.session.director.job())
                })),
        );
        for (index, title) in d.page.jobs.iter().enumerate() {
            body = body.child(
                line()
                    .child(label(title, SOFT).flex_1().truncate())
                    .child(chip(
                        format!("delete-job-{index}"),
                        "×",
                        false,
                        cx,
                        move |s, _| {
                            s.direct(json!({"action":"deleteJob","index":index}));
                        },
                    )),
            );
        }
        if d.page.rendering {
            body = body.child(chip(
                "movie-stop",
                "取消当前输出",
                false,
                cx,
                |s, _| s.direct(json!({"action":"cancelShots"})),
            ));
        } else if !d.page.jobs.is_empty() {
            body = body.child(chip(
                "movie-render",
                "开始输出至 Captures",
                true,
                cx,
                |s, w| {
                    if commands::confirm(
                        w,
                        "按当前场景快照渲染整个队列？PNG 序列可能占用较多磁盘空间。",
                    ) {
                        s.direct(json!({"action":"renderShots"}));
                    }
                },
            ));
        }
        body.child(note(&d.page.render_status)).child(note(
            "点刷新查看进度。分段输出会从零帧回放，确保模拟和历史连续。",
        ))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn scatter_keeps_stable_sample_ids_and_world_units() {
        let mut panel = Director::default();
        panel.pool = vec![[123, 3], [412, 1]];
        panel.path = Some([765, 3]);
        let msg = panel.scatter(88);
        assert_eq!(msg["sources"], json!([[123, 3], [412, 1]]));
        assert_eq!(msg["center"], 88);
        assert_eq!(msg["path"], json!([765, 3]));
        assert_eq!(msg["spacing"], 0.5);
        assert_eq!(msg["radius"], 4.0);
    }

    #[test]
    fn missing_group_returns_to_full_list() {
        let mut panel = Director::default();
        panel.group = Some("月光".into());
        let page: Page = serde_json::from_value(json!({
            "revision":2, "sun":1, "lamps":[], "paths":[], "looks":["13:03:00",""],
            "solo":false, "message":""
        }))
        .unwrap();
        panel.update(page);
        assert!(panel.group.is_none());
        assert_eq!(panel.page.looks[0], "13:03:00");
    }
}
