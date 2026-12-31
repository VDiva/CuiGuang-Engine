//! Local-space two-sided raycasts with front-to-back slab ordering and spatial BVH support.
//! No ownership crosses the ABI; all input/output buffers are owned by the caller.
use std::slice;

type Point = [f32; 3];

#[repr(C)]
pub struct Vertex {
    position: Point,
    attributes: [f32; 9],
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct PickBox {
    min: Point,
    max: Point,
    start: u32,
    end: u32,
}

/// Compact 32-byte flat BVH node.
/// When `tri_count > 0`, this is a leaf covering `tri_order[left_or_first .. left_or_first + tri_count]`.
/// When `tri_count == 0`, this is an internal node whose children are `left = left_or_first` and `right = left_or_first + 1`
/// (Wait: we store `left` in `left_or_first` and `right` in `right_or_count`? Even cleaner:
/// if `count > 0` => leaf (`first = data`, `count = count`), else internal (`left = data`, `right = right_or_neg`? No,
/// keep `right` in `data + 1` by pre-allocating sibling pairs together!)).
/// In this layout:
/// - Leaf (`count > 0`): `first_or_left` = start index in `tri_order`, `count` = triangle count.
/// - Internal (`count == 0`): `first_or_left` = index of left child; right child is `first_or_left + 1`.
#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct BvhNode {
    pub min: Point,
    pub first_or_left: u32,
    pub max: Point,
    pub count: u32,
}

#[repr(C)]
pub struct Query {
    origin: Point,
    direction: Point,
    near: f32,
    closest: f32,
    inverse: [[f32; 4]; 4],
    normal: Point,
}

const _: () = assert!(
    size_of::<Vertex>() == 48
        && size_of::<PickBox>() == 32
        && size_of::<BvhNode>() == 32
        && size_of::<Query>() == 108
);

#[inline(always)]
fn dot(a: Point, b: Point) -> f32 {
    a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
}

#[inline(always)]
fn sub(a: Point, b: Point) -> Point {
    [a[0] - b[0], a[1] - b[1], a[2] - b[2]]
}

#[inline(always)]
fn cross(a: Point, b: Point) -> Point {
    [
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0],
    ]
}

#[inline(always)]
fn min3(a: Point, b: Point) -> Point {
    [a[0].min(b[0]), a[1].min(b[1]), a[2].min(b[2])]
}

#[inline(always)]
fn max3(a: Point, b: Point) -> Point {
    [a[0].max(b[0]), a[1].max(b[1]), a[2].max(b[2])]
}

#[inline(always)]
fn slab_distance(min: Point, max: Point, ray: &Query) -> Option<f32> {
    let (mut near, mut far) = (ray.near, ray.closest);
    for axis in 0..3 {
        let p = ray.origin[axis];
        let d = ray.direction[axis];
        if d == 0.0 {
            if p < min[axis] || p > max[axis] {
                return None;
            }
            continue;
        }
        // Keep division and inclusive edges identical to PickBox.Intersects.
        let a = (min[axis] - p) / d;
        let z = (max[axis] - p) / d;
        near = near.max(a.min(z));
        far = far.min(a.max(z));
        if near > far {
            return None;
        }
    }
    Some(near)
}

#[inline(always)]
fn intersects(b: &PickBox, ray: &Query) -> bool {
    slab_distance(b.min, b.max, ray).is_some()
}

#[inline(always)]
fn test_triangle(vertices: &[Vertex], i: u32, j: u32, k: u32, ray: &mut Query) -> Option<()> {
    let a = vertices.get(i as usize)?.position;
    let e = sub(vertices.get(j as usize)?.position, a);
    let f = sub(vertices.get(k as usize)?.position, a);
    let h = cross(ray.direction, f);
    let det = dot(e, h);
    if det == 0.0 {
        return Some(());
    }
    let offset = sub(ray.origin, a);
    let u = dot(offset, h) / det;
    if !(0.0..=1.0).contains(&u) {
        return Some(());
    }
    let q = cross(offset, e);
    let w = dot(ray.direction, q) / det;
    if w < 0.0 || u + w > 1.0 {
        return Some(());
    }
    let distance = dot(f, q) / det;
    if !(distance > ray.near && distance < ray.closest) {
        return Some(());
    }
    // Row-vector convention. Keep the ray unnormalised under scaling,
    // and transform the normal with the inverse transpose. The caller
    // normalises and faces it towards the viewer once per winning mesh.
    let n = cross(e, f);
    let normal = std::array::from_fn(|row_idx| {
        let row = ray.inverse[row_idx];
        dot(n, [row[0], row[1], row[2]])
    });
    if dot(normal, normal) != 0.0 {
        ray.normal = normal;
        ray.closest = distance;
    }
    Some(())
}

fn cast_block(vertices: &[Vertex], indices: &[u32], b: &PickBox, ray: &mut Query) -> Option<()> {
    let block = indices.get(b.start as usize..b.end as usize)?;
    for &[i, j, k] in block.as_chunks::<3>().0 {
        test_triangle(vertices, i, j, k, ray)?;
    }
    Some(())
}

fn cast(vertices: &[Vertex], indices: &[u32], boxes: &[PickBox], ray: &mut Query) -> Option<()> {
    if boxes.len() <= 16 {
        for b in boxes {
            if boxes.len() > 1 && !intersects(b, ray) {
                continue;
            }
            cast_block(vertices, indices, b, ray)?;
        }
        return Some(());
    }
    // For larger box arrays, collect hit boxes with entry t and traverse front-to-back
    // so early hits tighten `ray.closest` and skip distant blocks immediately.
    let mut hits: Vec<(f32, usize)> = Vec::new();
    for (idx, b) in boxes.iter().enumerate() {
        if let Some(t) = slab_distance(b.min, b.max, ray) {
            hits.push((t, idx));
        }
    }
    hits.sort_unstable_by(|a, b| a.0.total_cmp(&b.0));
    for (t_near, idx) in hits {
        if t_near >= ray.closest {
            break;
        }
        cast_block(vertices, indices, &boxes[idx], ray)?;
    }
    Some(())
}

/// Return 1 when the scan completed (including a miss), 0 to use the managed
/// reference for malformed index data. The root box was checked in World.cs.
///
/// # Safety
/// The three aligned input arrays must remain readable at their stated lengths
/// throughout the call. `query` is a disjoint writable Query.
#[no_mangle]
pub unsafe extern "C" fn cg_pick_mesh(
    vertices: *const Vertex,
    vertex_count: u32,
    indices: *const u32,
    index_count: u32,
    boxes: *const PickBox,
    box_count: u32,
    query: *mut Query,
) -> i32 {
    if vertices.is_null()
        || indices.is_null()
        || boxes.is_null()
        || box_count < 2
        || query.is_null()
    {
        return 0;
    }
    let vertices = slice::from_raw_parts(vertices, vertex_count as usize);
    let indices = slice::from_raw_parts(indices, index_count as usize);
    let boxes = &slice::from_raw_parts(boxes, box_count as usize)[1..];
    cast(vertices, indices, boxes, &mut *query).is_some() as i32
}

#[derive(Clone, Copy)]
struct TriBounds {
    tri_index: u32,
    min: Point,
    max: Point,
    centroid: Point,
}

const BVH_LEAF_TRIS: usize = 8;
const BVH_MAX_DEPTH: usize = 48;

fn build_bvh_recursive(
    tris: &mut [TriBounds],
    range_start: usize,
    depth: usize,
    nodes: &mut Vec<BvhNode>,
    node_idx: usize,
) {
    let mut bmin = [f32::INFINITY; 3];
    let mut bmax = [f32::NEG_INFINITY; 3];
    let mut cmin = [f32::INFINITY; 3];
    let mut cmax = [f32::NEG_INFINITY; 3];
    for t in tris.iter() {
        bmin = min3(bmin, t.min);
        bmax = max3(bmax, t.max);
        cmin = min3(cmin, t.centroid);
        cmax = max3(cmax, t.centroid);
    }
    nodes[node_idx].min = bmin;
    nodes[node_idx].max = bmax;

    if tris.len() <= BVH_LEAF_TRIS || depth >= BVH_MAX_DEPTH {
        nodes[node_idx].first_or_left = range_start as u32;
        nodes[node_idx].count = tris.len() as u32;
        return;
    }

    // Choose split axis with largest centroid extent and evaluate binned SAH (8 bins).
    let extent = sub(cmax, cmin);
    let mut best_axis = 0usize;
    if extent[1] > extent[best_axis] {
        best_axis = 1;
    }
    if extent[2] > extent[best_axis] {
        best_axis = 2;
    }

    let axis_span = extent[best_axis];
    let split_mid = if axis_span <= 1e-7 {
        tris.len() / 2
    } else {
        const BINS: usize = 8;
        let mut bin_count = [0u32; BINS];
        let mut bin_min = [[f32::INFINITY; 3]; BINS];
        let mut bin_max = [[f32::NEG_INFINITY; 3]; BINS];
        let scale = (BINS as f32) / axis_span;
        for t in tris.iter() {
            let bin = (((t.centroid[best_axis] - cmin[best_axis]) * scale) as usize).min(BINS - 1);
            bin_count[bin] += 1;
            bin_min[bin] = min3(bin_min[bin], t.min);
            bin_max[bin] = max3(bin_max[bin], t.max);
        }
        let area = |lo: Point, hi: Point| -> f32 {
            let e = sub(hi, lo);
            if e[0] < 0.0 || e[1] < 0.0 || e[2] < 0.0 {
                0.0
            } else {
                e[0] * e[1] + e[1] * e[2] + e[2] * e[0]
            }
        };
        let mut left_area = [0.0f32; BINS - 1];
        let mut left_cnt = [0u32; BINS - 1];
        let (mut lmin, mut lmax, mut lsum) = ([f32::INFINITY; 3], [f32::NEG_INFINITY; 3], 0u32);
        for i in 0..(BINS - 1) {
            if bin_count[i] > 0 {
                lsum += bin_count[i];
                lmin = min3(lmin, bin_min[i]);
                lmax = max3(lmax, bin_max[i]);
            }
            left_cnt[i] = lsum;
            left_area[i] = area(lmin, lmax);
        }
        let (mut rmin, mut rmax, mut rsum) = ([f32::INFINITY; 3], [f32::NEG_INFINITY; 3], 0u32);
        let mut best_cost = f32::INFINITY;
        let mut best_split = 0usize;
        for i in (0..(BINS - 1)).rev() {
            let bi = i + 1;
            if bin_count[bi] > 0 {
                rsum += bin_count[bi];
                rmin = min3(rmin, bin_min[bi]);
                rmax = max3(rmax, bin_max[bi]);
            }
            if left_cnt[i] > 0 && rsum > 0 {
                let cost = (left_cnt[i] as f32) * left_area[i] + (rsum as f32) * area(rmin, rmax);
                if cost < best_cost {
                    best_cost = cost;
                    best_split = bi;
                }
            }
        }
        if best_split > 0 {
            let pivot = cmin[best_axis] + (best_split as f32) * (axis_span / (BINS as f32));
            let mut left = 0usize;
            let mut right = tris.len();
            while left < right {
                if tris[left].centroid[best_axis] < pivot {
                    left += 1;
                } else {
                    right -= 1;
                    tris.swap(left, right);
                }
            }
            if left == 0 || left == tris.len() {
                tris.len() / 2
            } else {
                left
            }
        } else {
            tris.len() / 2
        }
    };

    let left_idx = nodes.len();
    nodes.push(BvhNode {
        min: [0.0; 3],
        first_or_left: 0,
        max: [0.0; 3],
        count: 0,
    });
    nodes.push(BvhNode {
        min: [0.0; 3],
        first_or_left: 0,
        max: [0.0; 3],
        count: 0,
    });
    nodes[node_idx].first_or_left = left_idx as u32;
    nodes[node_idx].count = 0;

    let (left_slice, right_slice) = tris.split_at_mut(split_mid);
    build_bvh_recursive(left_slice, range_start, depth + 1, nodes, left_idx);
    build_bvh_recursive(right_slice, range_start + split_mid, depth + 1, nodes, left_idx + 1);
}

fn build_triangle_bvh(vertices: &[Vertex], indices: &[u32]) -> Option<(Vec<BvhNode>, Vec<u32>)> {
    let tri_count = indices.len() / 3;
    if tri_count == 0 {
        return Some((Vec::new(), Vec::new()));
    }
    let mut tris = Vec::with_capacity(tri_count);
    for t in 0..tri_count {
        let i0 = *indices.get(t * 3)? as usize;
        let i1 = *indices.get(t * 3 + 1)? as usize;
        let i2 = *indices.get(t * 3 + 2)? as usize;
        let p0 = vertices.get(i0)?.position;
        let p1 = vertices.get(i1)?.position;
        let p2 = vertices.get(i2)?.position;
        let lo = min3(min3(p0, p1), p2);
        let hi = max3(max3(p0, p1), p2);
        let centroid = [
            (p0[0] + p1[0] + p2[0]) * (1.0 / 3.0),
            (p0[1] + p1[1] + p2[1]) * (1.0 / 3.0),
            (p0[2] + p1[2] + p2[2]) * (1.0 / 3.0),
        ];
        tris.push(TriBounds {
            tri_index: t as u32,
            min: lo,
            max: hi,
            centroid,
        });
    }
    let mut nodes = Vec::with_capacity(tri_count.min(2) + (tri_count / 2));
    nodes.push(BvhNode {
        min: [0.0; 3],
        first_or_left: 0,
        max: [0.0; 3],
        count: 0,
    });
    build_bvh_recursive(&mut tris, 0, 0, &mut nodes, 0);
    let tri_order = tris.into_iter().map(|t| t.tri_index).collect();
    Some((nodes, tri_order))
}

fn cast_bvh(
    vertices: &[Vertex],
    indices: &[u32],
    tri_order: &[u32],
    nodes: &[BvhNode],
    ray: &mut Query,
) -> Option<()> {
    if nodes.is_empty() {
        return Some(());
    }
    if slab_distance(nodes[0].min, nodes[0].max, ray).is_none() {
        return Some(());
    }
    let mut stack = [(0usize, 0.0f32); 64];
    let mut sp = 1usize;
    stack[0] = (0, ray.near);

    while sp > 0 {
        sp -= 1;
        let (idx, t_entry) = stack[sp];
        if t_entry >= ray.closest {
            continue;
        }
        let node = *nodes.get(idx)?;
        if node.count > 0 {
            let start = node.first_or_left as usize;
            let end = start.checked_add(node.count as usize)?;
            let slice = tri_order.get(start..end)?;
            for &tri in slice {
                let base = (tri as usize).checked_mul(3)?;
                let i = *indices.get(base)?;
                let j = *indices.get(base + 1)?;
                let k = *indices.get(base + 2)?;
                test_triangle(vertices, i, j, k, ray)?;
            }
        } else {
            let left = node.first_or_left as usize;
            let right = left + 1;
            let ln = nodes.get(left)?;
            let rn = nodes.get(right)?;
            let hit_l = slab_distance(ln.min, ln.max, ray);
            let hit_r = slab_distance(rn.min, rn.max, ray);
            match (hit_l, hit_r) {
                (Some(tl), Some(tr)) => {
                    // Push farther child first so nearer child is popped first.
                    if sp + 2 <= stack.len() {
                        if tl <= tr {
                            stack[sp] = (right, tr);
                            stack[sp + 1] = (left, tl);
                        } else {
                            stack[sp] = (left, tl);
                            stack[sp + 1] = (right, tr);
                        }
                        sp += 2;
                    }
                }
                (Some(tl), None) => {
                    if sp < stack.len() {
                        stack[sp] = (left, tl);
                        sp += 1;
                    }
                }
                (None, Some(tr)) => {
                    if sp < stack.len() {
                        stack[sp] = (right, tr);
                        sp += 1;
                    }
                }
                (None, None) => {}
            }
        }
    }
    Some(())
}

/// Build a flat binned-SAH triangle BVH into caller-owned buffers.
/// Returns the number of BVH nodes required (<= 2 * tri_count), or -1 on invalid input.
/// If `out_nodes` has fewer than the required nodes (or is null), returns the required count without writing.
///
/// # Safety
/// Input vertex/index arrays must be readable for their stated counts. Output arrays, when non-null,
/// must be writable for `max_nodes` and `max_tris` respectively.
#[no_mangle]
pub unsafe extern "C" fn cg_build_bvh(
    vertices: *const Vertex,
    vertex_count: u32,
    indices: *const u32,
    index_count: u32,
    out_nodes: *mut BvhNode,
    max_nodes: u32,
    out_tri_order: *mut u32,
    max_tris: u32,
) -> i32 {
    if vertices.is_null() || indices.is_null() {
        return -1;
    }
    let vertices = slice::from_raw_parts(vertices, vertex_count as usize);
    let indices = slice::from_raw_parts(indices, index_count as usize);
    let Some((nodes, tri_order)) = build_triangle_bvh(vertices, indices) else {
        return -1;
    };
    let needed_nodes = nodes.len();
    let needed_tris = tri_order.len();
    if !out_nodes.is_null()
        && !out_tri_order.is_null()
        && (max_nodes as usize) >= needed_nodes
        && (max_tris as usize) >= needed_tris
    {
        if needed_nodes > 0 {
            slice::from_raw_parts_mut(out_nodes, needed_nodes).copy_from_slice(&nodes);
        }
        if needed_tris > 0 {
            slice::from_raw_parts_mut(out_tri_order, needed_tris).copy_from_slice(&tri_order);
        }
    }
    needed_nodes as i32
}

/// Raycast a mesh using a flat BVH previously built by `cg_build_bvh`.
/// Returns 1 on completed scan (hit or miss), 0 on invalid inputs.
///
/// # Safety
/// All input slices must remain readable for their stated lengths, and `query` must be writable.
#[no_mangle]
pub unsafe extern "C" fn cg_pick_bvh(
    vertices: *const Vertex,
    vertex_count: u32,
    indices: *const u32,
    index_count: u32,
    tri_order: *const u32,
    tri_count: u32,
    nodes: *const BvhNode,
    node_count: u32,
    query: *mut Query,
) -> i32 {
    if vertices.is_null()
        || indices.is_null()
        || tri_order.is_null()
        || nodes.is_null()
        || node_count == 0
        || query.is_null()
    {
        return 0;
    }
    let vertices = slice::from_raw_parts(vertices, vertex_count as usize);
    let indices = slice::from_raw_parts(indices, index_count as usize);
    let tri_order = slice::from_raw_parts(tri_order, tri_count as usize);
    let nodes = slice::from_raw_parts(nodes, node_count as usize);
    cast_bvh(vertices, indices, tri_order, nodes, &mut *query).is_some() as i32
}

#[cfg(test)]
mod tests {
    use super::*;

    fn ray() -> Query {
        Query {
            origin: [0., 0., 4.],
            direction: [0., 0., -2.],
            near: 0.,
            closest: f32::INFINITY,
            inverse: [
                [-2., 0., 0.5, 0.],
                [0., 1., 0., 0.],
                [0., 0., 2., 0.],
                [9., 2., 1., 1.],
            ],
            normal: [0.; 3],
        }
    }

    fn vertices() -> [Vertex; 6] {
        std::array::from_fn(|i| {
            let [x, y] = [[-1., -1.], [1., -1.], [0., 1.]][i % 3];
            Vertex {
                position: [x, y, if i < 3 { -3. } else { 1. }],
                attributes: [0.; 9],
            }
        })
    }

    fn block(z: f32, start: u32) -> PickBox {
        PickBox {
            min: [-1., -1., z],
            max: [1., 1., z],
            start,
            end: start + 3,
        }
    }

    #[test]
    fn nearest_backface_nonuniform_scale_and_reflection() {
        let vertices = vertices();
        let boxes = [block(-3., 0), block(1., 3)];
        let mut q = ray();
        cast(&vertices, &[0, 1, 2, 5, 4, 3], &boxes, &mut q).unwrap();
        assert_eq!(q.closest, 1.5);
        assert_eq!(q.normal, [-2., 0., -8.]);
        // An equal-distance triangle must not replace a previous hit.
        cast(&vertices, &[0, 1, 2, 3, 4, 5], &boxes, &mut q).unwrap();
        assert_eq!(q.normal, [-2., 0., -8.]);
        q.near = 1.5;
        q.closest = f32::INFINITY;
        cast(&vertices, &[0, 1, 2, 3, 4, 5], &boxes, &mut q).unwrap();
        assert_eq!(q.closest, 3.5);
    }

    #[test]
    fn parallel_slabs_edges_and_invalid_indices() {
        let mut q = ray();
        q.origin[0] = 1.;
        assert!(intersects(&block(1., 0), &q));
        q.origin[0] = 1.001;
        assert!(!intersects(&block(1., 0), &q));
        let mut q = ray();
        let boxes = [block(1., 0)];
        assert!(cast(&vertices(), &[0, 1, u32::MAX], &boxes, &mut q).is_none());
        assert!(cast(&vertices(), &[0, 1], &boxes, &mut q).is_none());
        cast(&vertices(), &[1, 1, 1], &boxes, &mut q).unwrap();
        assert_eq!(q.closest, f32::INFINITY);
    }

    #[test]
    fn bvh_matches_exhaustive_raycast_on_scattered_mesh() {
        // 100 triangles scattered in 3D space (deliberately scrambled index order).
        let mut verts = Vec::new();
        let mut indices = Vec::new();
        for k in 0..100u32 {
            let z = ((k * 37) % 100) as f32 * 0.5 - 25.0;
            let x = ((k * 13) % 11) as f32 * 1.5 - 7.5;
            let y = ((k * 7) % 9) as f32 * 1.5 - 6.0;
            let base = verts.len() as u32;
            verts.push(Vertex { position: [x - 0.6, y - 0.6, z], attributes: [0.; 9] });
            verts.push(Vertex { position: [x + 0.6, y - 0.6, z], attributes: [0.; 9] });
            verts.push(Vertex { position: [x, y + 0.6, z], attributes: [0.; 9] });
            indices.extend_from_slice(&[base, base + 1, base + 2]);
        }
        let mut nodes = vec![
            BvhNode { min: [0.; 3], first_or_left: 0, max: [0.; 3], count: 0 };
            200
        ];
        let mut tri_order = vec![0u32; 100];
        let count = unsafe {
            cg_build_bvh(
                verts.as_ptr(),
                verts.len() as u32,
                indices.as_ptr(),
                indices.len() as u32,
                nodes.as_mut_ptr(),
                nodes.len() as u32,
                tri_order.as_mut_ptr(),
                tri_order.len() as u32,
            )
        };
        assert!(count > 1 && (count as usize) <= nodes.len());

        let full_box = PickBox {
            min: [-100.; 3],
            max: [100.; 3],
            start: 0,
            end: indices.len() as u32,
        };
        let identity = [
            [1., 0., 0., 0.],
            [0., 1., 0., 0.],
            [0., 0., 1., 0.],
            [0., 0., 0., 1.],
        ];
        for r in 0..40 {
            let ox = (r % 8) as f32 * 1.8 - 6.3;
            let oy = (r / 8) as f32 * 2.2 - 4.4;
            let mut q_ref = Query {
                origin: [ox, oy, 30.0],
                direction: [0.05, -0.02, -1.0],
                near: 0.0,
                closest: f32::INFINITY,
                inverse: identity,
                normal: [0.; 3],
            };
            let mut q_bvh = Query {
                origin: q_ref.origin,
                direction: q_ref.direction,
                near: q_ref.near,
                closest: q_ref.closest,
                inverse: q_ref.inverse,
                normal: q_ref.normal,
            };
            cast(&verts, &indices, &[full_box], &mut q_ref).unwrap();
            let ok = unsafe {
                cg_pick_bvh(
                    verts.as_ptr(),
                    verts.len() as u32,
                    indices.as_ptr(),
                    indices.len() as u32,
                    tri_order.as_ptr(),
                    tri_order.len() as u32,
                    nodes.as_ptr(),
                    count as u32,
                    &mut q_bvh,
                )
            };
            assert_eq!(ok, 1);
            assert_eq!(q_bvh.closest, q_ref.closest);
        }
    }
}
