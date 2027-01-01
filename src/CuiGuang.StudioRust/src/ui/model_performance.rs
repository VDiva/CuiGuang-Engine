use super::model_panel::{control, section};
use super::*;
use model_inspector::{Cost, Info, Settings, Tab};
use std::path::Path;

const MIB: u64 = 1024 * 1024;
// Advisory, per visible instance. The preview timer includes GPU readback and
// is deliberately kept separate from these content budgets.
struct Profile {
    label: &'static str,
    triangles: u64,
    batches: u64,
    joints: u64,
    texture_mib: u64,
    resolution: u64,
}
const PROFILES: [Profile; 4] = [
    Profile {
        label: "桌面",
        triangles: 200_000,
        batches: 16,
        joints: 256,
        texture_mib: 256,
        resolution: 4096,
    },
    Profile {
        label: "集显",
        triangles: 80_000,
        batches: 8,
        joints: 128,
        texture_mib: 96,
        resolution: 2048,
    },
    Profile {
        label: "移动",
        triangles: 30_000,
        batches: 4,
        joints: 64,
        texture_mib: 32,
        resolution: 2048,
    },
    Profile {
        label: "VR",
        triangles: 50_000,
        batches: 6,
        joints: 96,
        texture_mib: 64,
        resolution: 2048,
    },
];

fn mib(bytes: u64) -> String {
    format!("{:.2} MiB", bytes as f64 / MIB as f64)
}

fn suggested(mut draft: Settings, cost: &Cost, obj: bool) -> Settings {
    draft.compact = !obj;
    draft.lod = if cost.skin_vertices > 0 { 2 } else { 3 };
    draft.compatible(obj)
}

fn note(text: impl Into<String>, color: u32) -> Div {
    div()
        .flex_none()
        .px_3()
        .py_1()
        .text_size(px(11.))
        .text_color(rgb(color))
        .child(text.into())
}

impl Studio {
    pub(super) fn model_performance(
        &self,
        info: &Info,
        file: &Path,
        cx: &mut Context<Self>,
    ) -> Div {
        let mut body = column().flex_none();
        let Some(c) = info.details.cost.as_ref() else {
            return body.child(note("当前检查进程未返回性能数据，请重新加载模型。", SOFT));
        };
        let models = &self.session.models;
        let mut choices = row().px_2().py_1().gap_1().flex_none();
        for (index, budget) in PROFILES.iter().enumerate() {
            let on = index == models.platform;
            choices = choices.child(
                row()
                    .id(("model-budget", index))
                    .flex_1()
                    .h(px(24.))
                    .rounded(px(3.))
                    .justify_center()
                    .bg(rgb(if on { CURRENT } else { HEAD }))
                    .cursor_pointer()
                    .hover(|b| b.bg(rgb(HOVER)))
                    .child(label(budget.label, if on { TEXT } else { SOFT }))
                    .on_click(cx.listener(move |s, _, _, cx| {
                        s.session.models.platform = index;
                        cx.notify();
                    })),
            );
        }
        let p = &PROFILES[models.platform];
        let metrics = [
            (
                "三角面",
                c.faces,
                p.triangles,
                "优先简化不可见面和高细分部位，给远景配置 LOD。",
            ),
            (
                "绘制批次",
                c.batches,
                p.batches,
                "合并可共用材质的部位，减少材质槽和重复实例。",
            ),
            (
                "骨骼",
                info.details.bones.len() as u64,
                p.joints,
                "核实骨骼用途，清理未使用的辅助骨骼。",
            ),
            (
                "纹理估算",
                c.texture_bytes,
                p.texture_mib * MIB,
                "降低大图分辨率，复用相同纹理。",
            ),
            (
                "纹理最长边",
                c.largest as u64,
                p.resolution,
                "优先缩小超出预算的贴图。",
            ),
        ];
        let exceeded = metrics.iter().filter(|(_, v, max, _)| v > max).count();
        body = body
            .child(section("单个模型预算"))
            .child(choices)
            .child(note(
                format!("{}参考值   ·   {} 项超出建议", p.label, exceeded),
                if exceeded > 0 { GOLD } else { GREEN },
            ));
        for (title, value, limit, advice) in metrics {
            let over = value > limit;
            let color = if over { GOLD } else { BLUE };
            let detail = if title == "纹理估算" {
                format!("{} / {}", mib(value), mib(limit))
            } else {
                format!("{value} / {limit}")
            };
            body = body.child(
                column()
                    .px_3()
                    .py_1()
                    .flex_none()
                    .gap_1()
                    .child(
                        row()
                            .gap_1()
                            .child(label(title, SOFT).flex_none())
                            .child(div().flex_1())
                            .child(label(detail, if over { GOLD } else { TEXT }).truncate()),
                    )
                    .child(
                        div()
                            .w_full()
                            .h(px(4.))
                            .rounded(px(2.))
                            .bg(rgb(BLACK))
                            .child(
                                div()
                                    .h_full()
                                    .rounded(px(2.))
                                    .bg(rgb(color))
                                    .w(gpui::relative((value as f32 / limit as f32).min(1.))),
                            ),
                    ),
            );
            if over {
                body = body.child(note(advice, GOLD));
            }
        }
        if c.unknown_images > 0 {
            body = body.child(note(
                format!(
                    "有 {} 张图片无法读取尺寸，未计入纹理估算。",
                    c.unknown_images
                ),
                GOLD,
            ));
        }
        body = body
            .child(note(
                "按默认场景全精度统计。每个部位计一次绘制，纹理按原尺寸 RGBA8 单层估算。",
                MUTED,
            ))
            .child(section("资源占用"))
            .child(note(
                format!(
                    "源文件 {}    ·    内嵌图像数据 {}",
                    mib(info.size),
                    mib(c.image_bytes)
                ),
                SOFT,
            ))
            .child(note(
                format!(
                    "网格缓冲估算 {}    ·    蒙皮顶点 {}",
                    mib(c.mesh_bytes),
                    c.skin_vertices
                ),
                SOFT,
            ))
            .child(note(
                format!(
                    "双组权重顶点 {}    ·    形态键 {}",
                    c.second_set,
                    info.details.shapes.len()
                ),
                SOFT,
            ));
        if c.faces > 0 {
            let obj = file
                .extension()
                .is_some_and(|e| e.eq_ignore_ascii_case("obj"));
            let draft = suggested(models.draft.unwrap_or(info.settings), c, obj);
            body = body
                .child(row().px_3().py_1().gap_1().child(control(
                    "stage-performance-settings",
                    "预填优化设置",
                    !models.saving
                        && !self.session.playing
                        && !self.doc.project_root.as_os_str().is_empty(),
                    false,
                    cx,
                    move |s, _| {
                        let state = &mut s.session.models;
                        state.draft = Some(draft);
                        state.set_tab(Tab::Model);
                        s.log("已预填 LOD 和可用的索引压缩选项，请在模型页确认并应用。");
                    },
                )))
                .child(note("预填不会改变源文件、纹理尺寸或近景面数。", MUTED));
        }
        body = body.child(section("最近一次预览 · 320 × 180"));
        if let Some(sample) = &models.sample {
            body = body
                .child(note(
                    format!(
                        "{}   ·   绘制 {} 次   ·   可见 {} 面",
                        if sample.software { "WARP" } else { "D3D11" },
                        sample.draws,
                        sample.faces
                    ),
                    TEXT,
                ))
                .child(note(
                    format!(
                        "GPU 蒙皮 {} 个网格   ·   渲染与回读 {:.2} ms",
                        sample.gpu_skin, sample.ms
                    ),
                    SOFT,
                ))
                .child(note(
                    "仅代表本机预览，包含回读时间，首次加载可能较慢。",
                    MUTED,
                ));
        } else {
            body = body.child(note("在模型或动画页加载预览后显示实测结果。", SOFT));
        }
        body.child(self.model_audit(info))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn optimization_keeps_instance_options_and_respects_skinning_and_obj() {
        let mut cost = Cost {
            faces: 40_000,
            batches: 2,
            mesh_bytes: 1_000_000,
            skin_vertices: 0,
            second_set: 0,
            image_bytes: 0,
            texture_bytes: 0,
            largest: 0,
            unknown_images: 0,
        };
        assert!(cost.faces > PROFILES[2].triangles && cost.faces < PROFILES[0].triangles);
        let original = Settings {
            axis: 2,
            collider: 4,
            scale: 0.15,
            ..Default::default()
        };
        let draft = suggested(original, &cost, false);
        assert!(draft.compact && draft.lod == 3);
        assert_eq!((draft.axis, draft.collider, draft.scale), (2, 4, 0.15));
        assert!(!suggested(original, &cost, true).compact);
        cost.skin_vertices = 1000;
        assert_eq!(suggested(original, &cost, false).lod, 2);
    }
}
