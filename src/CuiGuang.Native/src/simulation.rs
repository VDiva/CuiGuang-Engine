//! Synchronous calls on buffers pinned by NativeSimulation.cs. Matrix4x4 is row-major
//! and System.Numerics transforms row vectors. No borrowed pointer escapes a call.
use std::{mem::MaybeUninit, slice};

type V3 = [f32; 3];
type V4 = [f32; 4];
type Matrix = [V4; 4];

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Vertex {
    position: V3,
    normal: V3,
    color: V4,
    uv: [f32; 2],
}

#[inline(always)]
fn cross(a: V3, b: V3) -> V3 {
    [
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0],
    ]
}

#[inline(always)]
fn dot(a: V3, b: V3) -> f32 {
    a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
}

// Cofactors give the normal transform up to a uniform scale. A mirrored joint
// reverses its sign. Retain the bind normal on a collapsed transform.
#[derive(Clone, Copy)]
struct NormalBasis {
    axes: [V3; 3],
    reverse: bool,
}

impl NormalBasis {
    #[inline(always)]
    fn new(m: &Matrix) -> Self {
        let [x, y, z, _] = m.map(|v| [v[0], v[1], v[2]]);
        let yz = cross(y, z);
        Self {
            axes: [yz, cross(z, x), cross(x, y)],
            reverse: dot(x, yz) < 0.0,
        }
    }

    #[inline(always)]
    fn apply(&self, normal: V3, fallback: V3) -> V3 {
        let [x, y, z] = self.axes;
        let n = std::array::from_fn(|i| normal[0] * x[i] + normal[1] * y[i] + normal[2] * z[i]);
        let length2 = dot(n, n);
        if length2 > 1e-16 {
            let length = length2.sqrt();
            let divisor = if self.reverse { -length } else { length };
            n.map(|v| v / divisor)
        } else {
            fallback
        }
    }
}

#[inline(always)]
fn blend(base: &Matrix, bones: &[Matrix], joints: [i32; 4], weights: V4) -> Matrix {
    if weights == [1.0, 0.0, 0.0, 0.0] {
        return *bones.get(joints[0] as usize).unwrap_or(base);
    }
    let mut result = [[0.0; 4]; 4];
    let mut sum = 0.0;
    for (&joint, weight) in joints.iter().zip(weights) {
        if weight <= 0.0 {
            continue;
        }
        if let Some(bone) = bones.get(joint as usize) {
            sum += weight;
            for (dst, src) in result.iter_mut().zip(bone) {
                for c in 0..4 {
                    dst[c] += src[c] * weight;
                }
            }
        }
    }
    if sum > 0.0 {
        let inv = 1.0 / sum;
        result.map(|row| row.map(|x| x * inv))
    } else {
        *base
    }
}

#[inline(always)]
fn transform(m: &Matrix, p: V3) -> V3 {
    std::array::from_fn(|i| m[0][i] * p[0] + m[1][i] * p[1] + m[2][i] * p[2] + m[3][i])
}

/// Skin one complete mesh or apply a rigid node transform. The caller reconstructs
/// normals from indices if the glTF primitive does not contain a NORMAL accessor.
///
/// # Safety
/// All non-null vertex streams must be aligned and readable for `count` elements,
/// except `out`, which is exclusive and writable. `base` points to one matrix;
/// `bones` points to `bone_count` matrices when nonempty.
#[no_mangle]
pub unsafe extern "C" fn cg_skin(
    source: *const Vertex,
    positions: *const V3,
    normals: *const V3,
    joints: *const [i32; 4],
    weights: *const V4,
    base: *const Matrix,
    bones: *const Matrix,
    bone_count: u32,
    out: *mut MaybeUninit<Vertex>,
    count: u32,
) -> i32 {
    if count == 0 || source.is_null() || positions.is_null() || base.is_null() || out.is_null() {
        return 0;
    }
    let n = count as usize;
    let source = slice::from_raw_parts(source, n);
    let positions = slice::from_raw_parts(positions, n);
    let out = slice::from_raw_parts_mut(out, n);
    let normals = (!normals.is_null()).then(|| slice::from_raw_parts(normals, n));
    let skin = if bone_count == 0 {
        None
    } else {
        if bones.is_null() || joints.is_null() || weights.is_null() {
            return 0;
        }
        Some(Skin {
            bones: slice::from_raw_parts(bones, bone_count as usize),
            joints: slice::from_raw_parts(joints, n),
            weights: slice::from_raw_parts(weights, n),
        })
    };
    let input = Input {
        source,
        positions,
        normals,
        base: &*base,
        skin,
    };
    // Keep the serial SIMD loop for small meshes. Each worker writes a disjoint vertex range.
    if n >= if input.skin.is_some() { 16384 } else { 65536 } {
        if let Some(pool) = crate::workers() {
            use rayon::prelude::*;
            const CHUNK: usize = 4096;
            pool.install(|| {
                out.par_chunks_mut(CHUNK)
                    .enumerate()
                    .for_each(|(i, chunk)| {
                        let r = i * CHUNK..i * CHUNK + chunk.len();
                        let batch = Input {
                            source: &source[r.clone()],
                            positions: &positions[r.clone()],
                            normals: normals.map(|x| &x[r.clone()]),
                            base: input.base,
                            skin: input.skin.as_ref().map(|s| Skin {
                                bones: s.bones,
                                joints: &s.joints[r.clone()],
                                weights: &s.weights[r.clone()],
                            }),
                        };
                        dispatch_skin(batch, chunk);
                    })
            });
            return 1;
        }
    }
    dispatch_skin(input, out);
    1
}

fn dispatch_skin(input: Input<'_>, out: &mut [MaybeUninit<Vertex>]) {
    #[cfg(target_arch = "x86_64")]
    if is_x86_feature_detected!("avx2") {
        unsafe { skin_avx2(input, out) };
        return;
    }
    skin_vertices(input, out);
}

struct Skin<'a> {
    bones: &'a [Matrix],
    joints: &'a [[i32; 4]],
    weights: &'a [V4],
}

struct Input<'a> {
    source: &'a [Vertex],
    positions: &'a [V3],
    normals: Option<&'a [V3]>,
    base: &'a Matrix,
    skin: Option<Skin<'a>>,
}

// Compile the vertex loop twice. Older machines keep the portable path.
#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn skin_avx2(input: Input<'_>, out: &mut [MaybeUninit<Vertex>]) {
    skin_vertices(input, out);
}

#[inline(always)]
fn skin_vertices(input: Input<'_>, out: &mut [MaybeUninit<Vertex>]) {
    let Input {
        source,
        positions,
        normals,
        base,
        skin,
    } = input;
    let n = source.len();
    if let Some(Skin {
        bones,
        joints,
        weights,
    }) = skin
    {
        for i in 0..n {
            let mut v = source[i];
            let m = blend(base, bones, joints[i], weights[i]);
            v.position = transform(&m, positions[i]);
            v.normal = normals.map_or([0.0; 3], |a| NormalBasis::new(&m).apply(a[i], v.normal));
            out[i].write(v);
        }
    } else {
        let basis = NormalBasis::new(base);
        for i in 0..n {
            let mut v = source[i];
            v.position = transform(base, positions[i]);
            v.normal = normals.map_or([0.0; 3], |a| basis.apply(a[i], v.normal));
            out[i].write(v);
        }
    }
}

// The last byte mirrors Physics.Bounds.Sphere. Its C# bool must never be
// marshalled as a Win32 BOOL. We receive raw pinned struct memory instead.
#[repr(C)]
#[derive(Clone, Copy)]
pub struct Bounds {
    center: V3,
    half: V3,
    sphere: u8,
}

#[repr(C)]
pub struct Group {
    low: V3,
    high: V3,
    max_half: V3,
}

#[inline]
fn overlaps(a: Bounds, b: Bounds) -> bool {
    !(0..3).any(|i| (a.center[i] - b.center[i]).abs() > a.half[i] + b.half[i])
}

#[inline]
fn skip(g: &Group, a: Bounds) -> bool {
    // Comparing the range of centers and the maximum half-width separately
    // avoids rounding an endpoint inward at large world coordinates.
    (0..3).any(|i| {
        let radius = a.half[i] + g.max_half[i];
        g.low[i] - a.center[i] > radius || a.center[i] - g.high[i] > radius
    })
}

/// Return just the next overlapping pair. Contact resolution may move either
/// body or change script state, so a precomputed pair list would be incorrect.
///
/// # Safety
/// `bounds` points to `count` pinned Physics.Bounds. If present, `groups` has
/// ceil(count / width) entries, both arrays readable until the call returns.
#[no_mangle]
pub unsafe extern "C" fn cg_next_overlap(
    bounds: *const Bounds,
    count: u32,
    candidate: u32,
    start: u32,
    groups: *const Group,
    width: u32,
) -> u32 {
    if bounds.is_null() || candidate >= count || start >= count {
        return count;
    }
    let bounds = slice::from_raw_parts(bounds, count as usize);
    let size = width as usize;
    let groups = if groups.is_null() || size == 0 {
        &[][..]
    } else {
        slice::from_raw_parts(groups, bounds.len().div_ceil(size))
    };
    let a = bounds[candidate as usize];
    let scan = |begin: usize, end: usize| {
        bounds[begin..end]
            .iter()
            .enumerate()
            .find_map(|(offset, &b)| {
                let index = (begin + offset) as u32;
                (index != candidate && overlaps(a, b)).then_some(index)
            })
    };
    let mut first = start as usize;
    if groups.is_empty() {
        return scan(first, bounds.len()).unwrap_or(count);
    }
    let first_block = first / size;
    let mut end = (first_block + 1) * size;
    for group in &groups[first_block..] {
        if !skip(group, a) {
            if let Some(index) = scan(first, end.min(bounds.len())) {
                return index;
            }
        }
        first = end;
        end += size;
    }
    count
}

#[cfg(test)]
mod tests {
    use super::*;

    const IDENTITY: Matrix = [
        [1., 0., 0., 0.],
        [0., 1., 0., 0.],
        [0., 0., 1., 0.],
        [0., 0., 0., 1.],
    ];

    #[test]
    fn managed_buffer_sizes() {
        assert_eq!(size_of::<Vertex>(), 48);
        assert_eq!(size_of::<Bounds>(), 28);
        assert_eq!(size_of::<Group>(), 36);
        assert_eq!(size_of::<Matrix>(), 64);
    }

    #[test]
    fn four_weights_and_missing_joints() {
        let mut bones = [IDENTITY; 4];
        for (i, bone) in bones.iter_mut().enumerate() {
            bone[3][0] = i as f32;
        }
        let mixed = blend(&IDENTITY, &bones, [0, 1, 2, 3], [1., 2., 3., 4.]);
        assert_eq!(transform(&mixed, [1., 0., 0.]), [3., 0., 0.]);
        // Invalid influences must not reduce the weight of the valid ones.
        let partial = blend(&IDENTITY, &bones, [-1, 1, 2, 4], [4., 1., 1., 7.]);
        assert_eq!(partial[3][0], 1.5);
        assert_eq!(blend(&IDENTITY, &bones, [9; 4], [1., 0., 0., 0.]), IDENTITY);
        assert_eq!(blend(&IDENTITY, &bones, [1; 4], [0.; 4]), IDENTITY);
    }

    #[test]
    fn inverse_transpose_and_singular_fallback() {
        let mut mirrored = IDENTITY;
        mirrored[0][0] = -2.;
        mirrored[3] = [3., 4., 5., 1.];
        assert_eq!(transform(&mirrored, [1., 2., 3.]), [1., 6., 8.]);
        let normal = NormalBasis::new(&mirrored).apply([1., 1., 0.], [0.; 3]);
        assert!((normal[0] + 0.4472136).abs() < 1e-6);
        assert!((normal[1] - 0.8944272).abs() < 1e-6);
        let collapsed = NormalBasis::new(&[[0.; 4]; 4]);
        assert_eq!(collapsed.apply(normal, [1., 0., 0.]), [1., 0., 0.]);
    }

    #[test]
    fn ordered_broadphase_matches_exhaustive_scan() {
        let mut state = 87123u32;
        let mut unit = || {
            state = state.wrapping_mul(1664525).wrapping_add(1013904223);
            (state >> 8) as f32 / 16777216.
        };
        let mut boxes: Vec<_> = (0..355)
            .map(|i| Bounds {
                center: [i as f32 * 0.25, unit() * 6., unit() * 6.],
                half: [unit() * 2., unit(), unit()],
                sphere: 0,
            })
            .collect();
        // Exact contact on the last (short) block.
        boxes[0] = Bounds {
            center: [0.; 3],
            half: [1.; 3],
            sphere: 1,
        };
        boxes[354] = Bounds {
            center: [2.; 3],
            half: [1.; 3],
            sphere: 0,
        };
        let groups: Vec<_> = boxes
            .chunks(16)
            .map(|block| {
                let mut group = Group {
                    low: [f32::MAX; 3],
                    high: [f32::MIN; 3],
                    max_half: [0.; 3],
                };
                for b in block {
                    for i in 0..3 {
                        group.low[i] = group.low[i].min(b.center[i]);
                        group.high[i] = group.high[i].max(b.center[i]);
                        group.max_half[i] = group.max_half[i].max(b.half[i]);
                    }
                }
                group
            })
            .collect();
        let n = boxes.len() as u32;
        for (i, a) in boxes.iter().enumerate() {
            let mut start = 0;
            while start < n {
                let expected = (start..n)
                    .find(|&j| {
                        let b = &boxes[j as usize];
                        j as usize != i
                            && (0..3).all(|k| {
                                (a.center[k] - b.center[k]).abs() - (a.half[k] + b.half[k]) <= 0.
                            })
                    })
                    .unwrap_or(n);
                for groups_ptr in [groups.as_ptr(), std::ptr::null()] {
                    let hit = unsafe {
                        cg_next_overlap(boxes.as_ptr(), n, i as u32, start, groups_ptr, 16)
                    };
                    assert_eq!(hit, expected);
                }
                start = expected + 1;
            }
        }
    }
}
