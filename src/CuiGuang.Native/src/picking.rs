//! Local-space two-sided raycasts. The caller culls the whole mesh first and
//! pins its cached boxes and immutable buffers for one synchronous query.
use std::slice;

type Point = [f32; 3];

#[repr(C)]
pub struct Vertex {
    position: Point,
    attributes: [f32; 9],
}

#[repr(C)]
pub struct PickBox {
    min: Point,
    max: Point,
    start: u32,
    end: u32,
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

const _: () =
    assert!(size_of::<Vertex>() == 48 && size_of::<PickBox>() == 32 && size_of::<Query>() == 108);

#[inline(always)]
fn dot(a: Point, b: Point) -> f32 {
    a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
}

#[inline(always)]
fn sub(a: Point, b: Point) -> Point {
    std::array::from_fn(|i| a[i] - b[i])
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
fn intersects(b: &PickBox, ray: &Query) -> bool {
    let (mut near, mut far) = (ray.near, ray.closest);
    for axis in 0..3 {
        let p = ray.origin[axis];
        let d = ray.direction[axis];
        if d == 0.0 {
            if p < b.min[axis] || p > b.max[axis] {
                return false;
            }
            continue;
        }
        // Keep division and inclusive edges identical to PickBox.Intersects.
        let a = (b.min[axis] - p) / d;
        let z = (b.max[axis] - p) / d;
        near = near.max(a.min(z));
        far = far.min(a.max(z));
        if near > far {
            return false;
        }
    }
    true
}

#[inline(always)]
fn cast(vertices: &[Vertex], indices: &[u32], boxes: &[PickBox], ray: &mut Query) -> Option<()> {
    for b in boxes {
        // A single block has exactly the same bounds as the root.
        if boxes.len() > 1 && !intersects(b, ray) {
            continue;
        }
        let block = indices.get(b.start as usize..b.end as usize)?;
        for &[i, j, k] in block.as_chunks::<3>().0 {
            let a = vertices.get(i as usize)?.position;
            let e = sub(vertices.get(j as usize)?.position, a);
            let f = sub(vertices.get(k as usize)?.position, a);
            let h = cross(ray.direction, f);
            let det = dot(e, h);
            if det == 0.0 {
                continue;
            }
            let offset = sub(ray.origin, a);
            let u = dot(offset, h) / det;
            if !(0.0..=1.0).contains(&u) {
                continue;
            }
            let q = cross(offset, e);
            let w = dot(ray.direction, q) / det;
            if w < 0.0 || u + w > 1.0 {
                continue;
            }
            let distance = dot(f, q) / det;
            if !(distance > ray.near && distance < ray.closest) {
                continue;
            }
            // Row-vector convention. Keep the ray unnormalised under scaling,
            // and transform the normal with the inverse transpose. The caller
            // normalises and faces it towards the viewer once per winning mesh.
            let n = cross(e, f);
            let normal = std::array::from_fn(|i| {
                let row = ray.inverse[i];
                dot(n, [row[0], row[1], row[2]])
            });
            if dot(normal, normal) != 0.0 {
                ray.normal = normal;
                ray.closest = distance;
            }
        }
    }
    Some(())
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn cast_avx2(
    vertices: &[Vertex],
    indices: &[u32],
    boxes: &[PickBox],
    ray: &mut Query,
) -> Option<()> {
    cast(vertices, indices, boxes, ray)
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
    #[cfg(target_arch = "x86_64")]
    if is_x86_feature_detected!("avx2") {
        return cast_avx2(vertices, indices, boxes, &mut *query).is_some() as i32;
    }
    cast(vertices, indices, boxes, &mut *query).is_some() as i32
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
}
