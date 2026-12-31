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
        let n = [
            normal[0] * x[0] + normal[1] * y[0] + normal[2] * z[0],
            normal[0] * x[1] + normal[1] * y[1] + normal[2] * z[1],
            normal[0] * x[2] + normal[1] * y[2] + normal[2] * z[2],
        ];
        let length2 = dot(n, n);
        if length2 > 1e-16 {
            let length = length2.sqrt();
            let divisor = if self.reverse { -length } else { length };
            [n[0] / divisor, n[1] / divisor, n[2] / divisor]
        } else {
            fallback
        }
    }
}

#[inline(always)]
fn blend(
    base: &Matrix,
    bones: &[Matrix],
    joints: [i32; 4],
    weights: V4,
) -> (Matrix, Option<usize>) {
    if weights[1] <= 0.0 && weights[2] <= 0.0 && weights[3] <= 0.0 && weights[0] > 0.0 {
        let idx = joints[0] as usize;
        return match bones.get(idx) {
            Some(bone) => (*bone, Some(idx)),
            None => (*base, None),
        };
    }
    let mut result = [[0.0; 4]; 4];
    let mut sum = 0.0;
    let mut active_count = 0u32;
    let mut single_idx = 0usize;
    for (&joint, weight) in joints.iter().zip(weights) {
        if weight <= 0.0 {
            continue;
        }
        let idx = joint as usize;
        if let Some(bone) = bones.get(idx) {
            sum += weight;
            active_count += 1;
            single_idx = idx;
            for (dst, src) in result.iter_mut().zip(bone) {
                for c in 0..4 {
                    dst[c] += src[c] * weight;
                }
            }
        }
    }
    if active_count == 1 {
        (bones[single_idx], Some(single_idx))
    } else if sum > 0.0 {
        let inv = 1.0 / sum;
        (result.map(|row| row.map(|x| x * inv)), None)
    } else {
        (*base, None)
    }
}

#[inline(always)]
fn transform(m: &Matrix, p: V3) -> V3 {
    [
        m[0][0] * p[0] + m[1][0] * p[1] + m[2][0] * p[2] + m[3][0],
        m[0][1] * p[0] + m[1][1] * p[1] + m[2][1] * p[2] + m[3][1],
        m[0][2] * p[0] + m[1][2] * p[1] + m[2][2] * p[2] + m[3][2],
    ]
}

struct Skin<'a> {
    bones: &'a [Matrix],
    bone_bases: &'a [NormalBasis],
    joints: &'a [[i32; 4]],
    weights: &'a [V4],
}

struct Input<'a> {
    source: &'a [Vertex],
    positions: &'a [V3],
    normals: Option<&'a [V3]>,
    base: &'a Matrix,
    base_normal: NormalBasis,
    skin: Option<Skin<'a>>,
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
    let base_ref = &*base;
    let base_normal = NormalBasis::new(base_ref);

    // Precompute per-bone NormalBasis once per call rather than recomputing cofactors
    // for every single-influence vertex.
    let mut bone_bases_storage: Vec<NormalBasis> = Vec::new();
    let skin = if bone_count == 0 {
        None
    } else {
        if bones.is_null() || joints.is_null() || weights.is_null() {
            return 0;
        }
        let bones_slice = slice::from_raw_parts(bones, bone_count as usize);
        if normals.is_some() {
            bone_bases_storage = bones_slice.iter().map(NormalBasis::new).collect();
        }
        Some(Skin {
            bones: bones_slice,
            bone_bases: &bone_bases_storage,
            joints: slice::from_raw_parts(joints, n),
            weights: slice::from_raw_parts(weights, n),
        })
    };

    let input = Input {
        source,
        positions,
        normals,
        base: base_ref,
        base_normal,
        skin,
    };

    // Realistic parallel thresholds for engine meshes (skinned >= 2048, rigid >= 8192).
    if n >= if input.skin.is_some() { 2048 } else { 8192 } {
        if let Some(pool) = crate::workers() {
            use rayon::prelude::*;
            const CHUNK: usize = 512;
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
                            base_normal: input.base_normal,
                            skin: input.skin.as_ref().map(|s| Skin {
                                bones: s.bones,
                                bone_bases: s.bone_bases,
                                joints: &s.joints[r.clone()],
                                weights: &s.weights[r.clone()],
                            }),
                        };
                        skin_vertices(batch, chunk);
                    })
            });
            return 1;
        }
    }
    skin_vertices(input, out);
    1
}

#[inline(always)]
fn skin_vertices(input: Input<'_>, out: &mut [MaybeUninit<Vertex>]) {
    let Input {
        source,
        positions,
        normals,
        base,
        base_normal,
        skin,
    } = input;
    let n = source.len();
    if let Some(Skin {
        bones,
        bone_bases,
        joints,
        weights,
    }) = skin
    {
        if let Some(normals) = normals {
            for i in 0..n {
                let mut v = source[i];
                let (m, single_bone) = blend(base, bones, joints[i], weights[i]);
                v.position = transform(&m, positions[i]);
                let basis = match single_bone {
                    Some(bone_idx) => bone_bases[bone_idx],
                    None => NormalBasis::new(&m),
                };
                v.normal = basis.apply(normals[i], v.normal);
                out[i].write(v);
            }
        } else {
            for i in 0..n {
                let mut v = source[i];
                let (m, _) = blend(base, bones, joints[i], weights[i]);
                v.position = transform(&m, positions[i]);
                v.normal = [0.0; 3];
                out[i].write(v);
            }
        }
    } else if let Some(normals) = normals {
        for i in 0..n {
            let mut v = source[i];
            v.position = transform(base, positions[i]);
            v.normal = base_normal.apply(normals[i], v.normal);
            out[i].write(v);
        }
    } else {
        for i in 0..n {
            let mut v = source[i];
            v.position = transform(base, positions[i]);
            v.normal = [0.0; 3];
            out[i].write(v);
        }
    }
}

// Explicit byte flag + 3-byte padding matching C# Physics.Bounds (28 bytes, no CLR bool).
#[repr(C)]
#[derive(Clone, Copy)]
pub struct Bounds {
    center: V3,
    half: V3,
    sphere: u8,
    _pad: [u8; 3],
}

#[repr(C)]
pub struct Group {
    low: V3,
    high: V3,
    max_half: V3,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct BroadphasePair {
    pub a: u32,
    pub b: u32,
}

const _: () = assert!(
    size_of::<Vertex>() == 48
        && size_of::<Bounds>() == 28
        && size_of::<Group>() == 36
        && size_of::<BroadphasePair>() == 8
        && size_of::<Matrix>() == 64
);

#[inline(always)]
fn is_finite_bounds(b: Bounds) -> bool {
    b.center[0].is_finite()
        && b.center[1].is_finite()
        && b.center[2].is_finite()
        && b.half[0].is_finite()
        && b.half[1].is_finite()
        && b.half[2].is_finite()
}

#[inline(always)]
fn overlaps(a: Bounds, b: Bounds) -> bool {
    !(0..3).any(|i| (a.center[i] - b.center[i]).abs() > a.half[i] + b.half[i])
}

#[inline(always)]
fn overlaps_yz(a: Bounds, b: Bounds) -> bool {
    (a.center[1] - b.center[1]).abs() <= a.half[1] + b.half[1]
        && (a.center[2] - b.center[2]).abs() <= a.half[2] + b.half[2]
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

/// Sweep-and-Prune (SAP) batch broadphase along the X axis.
/// Returns all unique overlapping candidate pairs (a < b) where at least one body is active
/// (when `active_flags` is non-null; `u8 != 0` marks active).
/// Non-finite bounds are safely ignored so NaN/Inf bodies never corrupt the sweep or hide neighbors.
///
/// Returns the total number of candidate pairs found. Up to `max_pairs` pairs are written to `out_pairs`.
/// If the return value exceeds `max_pairs`, the caller can resize and re-query. Returns -1 on invalid pointers.
///
/// # Safety
/// `bounds` must point to `count` readable `Bounds`. When non-null, `active_flags` must point to `count` bytes.
/// When `max_pairs > 0`, `out_pairs` must point to `max_pairs` writable `BroadphasePair` entries.
#[no_mangle]
pub unsafe extern "C" fn cg_broadphase_pairs(
    bounds: *const Bounds,
    count: u32,
    active_flags: *const u8,
    out_pairs: *mut BroadphasePair,
    max_pairs: u32,
) -> i32 {
    if count == 0 {
        return 0;
    }
    if bounds.is_null() || (max_pairs > 0 && out_pairs.is_null()) {
        return -1;
    }
    let n = count as usize;
    let bounds = slice::from_raw_parts(bounds, n);
    let flags = (!active_flags.is_null()).then(|| slice::from_raw_parts(active_flags, n));
    let out = if max_pairs == 0 {
        &mut [][..]
    } else {
        slice::from_raw_parts_mut(out_pairs, max_pairs as usize)
    };

    #[derive(Clone, Copy)]
    struct Entry {
        min_x: f32,
        max_x: f32,
        index: u32,
        next_active: u32,
    }

    let mut entries = Vec::with_capacity(n);
    for (idx, &b) in bounds.iter().enumerate() {
        if !is_finite_bounds(b) {
            continue;
        }
        entries.push(Entry {
            min_x: b.center[0] - b.half[0],
            max_x: b.center[0] + b.half[0],
            index: idx as u32,
            next_active: 0,
        });
    }

    entries.sort_unstable_by(|a, b| a.min_x.total_cmp(&b.min_x));

    // Link the active entries in sweep order without allocating a second list.
    // For an inactive left endpoint only those successors can produce pairs.
    // This also applies to follow-up sweeps where only corrected bodies are active.
    if let Some(flags) = flags {
        let mut next = entries.len() as u32;
        for (i, entry) in entries.iter_mut().enumerate().rev() {
            entry.next_active = next;
            if flags[entry.index as usize] != 0 {
                next = i as u32;
            }
        }
    }

    let mut total = 0usize;
    let cap = out.len();
    for (i, ea) in entries.iter().enumerate() {
        let active = flags.is_none_or(|f| f[ea.index as usize] != 0);
        let mut j = if active {
            i + 1
        } else {
            ea.next_active as usize
        };
        let ba = bounds[ea.index as usize];
        while j < entries.len() {
            let eb = &entries[j];
            if eb.min_x > ea.max_x {
                break;
            }
            j = if active {
                j + 1
            } else {
                eb.next_active as usize
            };
            let bb = bounds[eb.index as usize];
            if overlaps_yz(ba, bb) {
                if total < cap {
                    let (lo, hi) = if ea.index < eb.index {
                        (ea.index, eb.index)
                    } else {
                        (eb.index, ea.index)
                    };
                    out[total] = BroadphasePair { a: lo, b: hi };
                }
                total += 1;
            }
        }
    }

    // Canonicalize pair ordering so contact resolution remains deterministic across frames.
    if total <= cap && total > 1 {
        out[..total].sort_unstable_by_key(|p| ((p.a as u64) << 32) | (p.b as u64));
    }
    total.min(i32::MAX as usize) as i32
}

/// Legacy single-pair broadphase query kept for full ABI compatibility.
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

    fn make_bounds(center: V3, half: V3, sphere: u8) -> Bounds {
        Bounds {
            center,
            half,
            sphere,
            _pad: [0; 3],
        }
    }

    #[test]
    fn managed_buffer_sizes() {
        assert_eq!(size_of::<Vertex>(), 48);
        assert_eq!(size_of::<Bounds>(), 28);
        assert_eq!(size_of::<Group>(), 36);
        assert_eq!(size_of::<BroadphasePair>(), 8);
        assert_eq!(size_of::<Matrix>(), 64);
    }

    #[test]
    fn four_weights_and_missing_joints() {
        let mut bones = [IDENTITY; 4];
        for (i, bone) in bones.iter_mut().enumerate() {
            bone[3][0] = i as f32;
        }
        let (mixed, single) = blend(&IDENTITY, &bones, [0, 1, 2, 3], [1., 2., 3., 4.]);
        assert!(single.is_none());
        assert_eq!(transform(&mixed, [1., 0., 0.]), [3., 0., 0.]);
        // Invalid influences must not reduce the weight of the valid ones.
        let (partial, _) = blend(&IDENTITY, &bones, [-1, 1, 2, 4], [4., 1., 1., 7.]);
        assert_eq!(partial[3][0], 1.5);
        // Single valid joint out of 4 returns fast single-bone index.
        let (only_two, single_two) = blend(&IDENTITY, &bones, [-1, 2, -1, 9], [2., 3., 0., 1.]);
        assert_eq!(single_two, Some(2));
        assert_eq!(only_two[3][0], 2.0);
        assert_eq!(blend(&IDENTITY, &bones, [9; 4], [1., 0., 0., 0.]).0, IDENTITY);
        assert_eq!(blend(&IDENTITY, &bones, [1; 4], [0.; 4]).0, IDENTITY);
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
    fn skin_parallel_and_precomputed_bone_normals() {
        let n = 3000usize;
        let source = vec![
            Vertex {
                position: [0., 0., 0.],
                normal: [0., 0., 1.],
                color: [1.; 4],
                uv: [0., 0.],
            };
            n
        ];
        let positions = vec![[1., 2., 3.]; n];
        let normals = vec![[1., 1., 0.]; n];
        let joints: Vec<[i32; 4]> = (0..n)
            .map(|i| if i % 2 == 0 { [0, 0, 0, 0] } else { [0, 1, 0, 0] })
            .collect();
        let weights: Vec<V4> = (0..n)
            .map(|i| {
                if i % 2 == 0 {
                    [1., 0., 0., 0.]
                } else {
                    [0.5, 0.5, 0., 0.]
                }
            })
            .collect();
        let mut mirrored = IDENTITY;
        mirrored[0][0] = -2.;
        mirrored[3] = [3., 4., 5., 1.];
        let mut shifted = IDENTITY;
        shifted[3] = [0., 10., 0., 1.];
        let bones = [mirrored, shifted];
        let mut out = vec![MaybeUninit::<Vertex>::uninit(); n];

        let ok = unsafe {
            cg_skin(
                source.as_ptr(),
                positions.as_ptr(),
                normals.as_ptr(),
                joints.as_ptr(),
                weights.as_ptr(),
                &IDENTITY,
                bones.as_ptr(),
                bones.len() as u32,
                out.as_mut_ptr(),
                n as u32,
            )
        };
        assert_eq!(ok, 1);
        let first = unsafe { out[0].assume_init() };
        assert_eq!(first.position, [1., 6., 8.]);
        assert!((first.normal[0] + 0.4472136).abs() < 1e-6);
        assert!((first.normal[1] - 0.8944272).abs() < 1e-6);
        let second = unsafe { out[1].assume_init() };
        assert_eq!(second.position, [1., 9., 5.5]);

        // Null pointer safety
        let fail = unsafe {
            cg_skin(
                std::ptr::null(),
                positions.as_ptr(),
                normals.as_ptr(),
                joints.as_ptr(),
                weights.as_ptr(),
                &IDENTITY,
                bones.as_ptr(),
                bones.len() as u32,
                out.as_mut_ptr(),
                n as u32,
            )
        };
        assert_eq!(fail, 0);
    }

    #[test]
    fn sap_broadphase_matches_exhaustive_and_handles_nan_and_overflow() {
        let mut state = 1234567u32;
        let mut unit = || {
            state = state.wrapping_mul(1664525).wrapping_add(1013904223);
            (state >> 8) as f32 / 16777216.
        };
        let mut boxes: Vec<Bounds> = (0..320)
            .map(|i| {
                make_bounds(
                    [unit() * 40. - 20., unit() * 12., unit() * 12.],
                    [unit() * 2. + 0.1, unit() + 0.1, unit() + 0.1],
                    (i & 1) as u8,
                )
            })
            .collect();
        // Exact touching edge and a NaN collider that must not break sorting.
        boxes[0] = make_bounds([0., 0., 0.], [1., 1., 1.], 1);
        boxes[1] = make_bounds([2., 0., 0.], [1., 1., 1.], 0);
        boxes[2] = make_bounds([f32::NAN, 0., 0.], [1., 1., 1.], 0);

        let flags: Vec<u8> = (0..boxes.len()).map(|i| if i % 4 == 0 { 1 } else { 0 }).collect();

        let mut expected = Vec::new();
        for i in 0..boxes.len() {
            if !is_finite_bounds(boxes[i]) {
                continue;
            }
            for j in (i + 1)..boxes.len() {
                if !is_finite_bounds(boxes[j]) {
                    continue;
                }
                if (flags[i] | flags[j]) == 0 {
                    continue;
                }
                if overlaps(boxes[i], boxes[j]) {
                    expected.push(BroadphasePair {
                        a: i as u32,
                        b: j as u32,
                    });
                }
            }
        }

        // First test overflow reporting with a tiny buffer.
        let mut small = [BroadphasePair { a: 0, b: 0 }; 4];
        let count_small = unsafe {
            cg_broadphase_pairs(
                boxes.as_ptr(),
                boxes.len() as u32,
                flags.as_ptr(),
                small.as_mut_ptr(),
                small.len() as u32,
            )
        };
        assert_eq!(count_small as usize, expected.len());

        // Now full capacity.
        let mut out = vec![BroadphasePair { a: 0, b: 0 }; expected.len().max(1)];
        let count_full = unsafe {
            cg_broadphase_pairs(
                boxes.as_ptr(),
                boxes.len() as u32,
                flags.as_ptr(),
                out.as_mut_ptr(),
                out.len() as u32,
            )
        };
        assert_eq!(count_full as usize, expected.len());
        assert_eq!(&out[..expected.len()], &expected[..]);

        // Null pointer validation
        assert_eq!(
            unsafe { cg_broadphase_pairs(std::ptr::null(), 4, flags.as_ptr(), out.as_mut_ptr(), 4) },
            -1
        );
        assert_eq!(
            unsafe { cg_broadphase_pairs(boxes.as_ptr(), 4, flags.as_ptr(), std::ptr::null_mut(), 4) },
            -1
        );
        assert_eq!(
            unsafe { cg_broadphase_pairs(std::ptr::null(), 0, std::ptr::null(), std::ptr::null_mut(), 0) },
            0
        );
    }

    #[test]
    fn sap_equal_endpoints_and_sparse_active_masks() {
        let boxes = [make_bounds([0.; 3], [1.; 3], 0); 65];
        let mut flags = [0u8; 65];
        let mut out = [BroadphasePair { a: 0, b: 0 }; 65 * 64 / 2];
        // No filter, no active bodies, and sparse movers (including non-1 flags).
        for active in [None, Some(&[][..]), Some(&[0, 32, 64][..]), Some(&[64][..])] {
            flags.fill(0);
            for &i in active.unwrap_or_default() {
                flags[i] = 2;
            }
            let mask = if active.is_some() {
                flags.as_ptr()
            } else {
                std::ptr::null()
            };
            let count = unsafe {
                cg_broadphase_pairs(boxes.as_ptr(), 65, mask, out.as_mut_ptr(), out.len() as u32)
            };
            let mut expected = Vec::new();
            for a in 0..65 {
                for b in a + 1..65 {
                    if mask.is_null() || flags[a] != 0 || flags[b] != 0 {
                        expected.push(BroadphasePair {
                            a: a as u32,
                            b: b as u32,
                        });
                    }
                }
            }
            assert_eq!(count as usize, expected.len());
            assert_eq!(&out[..expected.len()], &expected);
        }
    }

    #[test]
    fn ordered_broadphase_matches_exhaustive_scan() {
        let mut state = 87123u32;
        let mut unit = || {
            state = state.wrapping_mul(1664525).wrapping_add(1013904223);
            (state >> 8) as f32 / 16777216.
        };
        let mut boxes: Vec<_> = (0..355)
            .map(|i| {
                make_bounds(
                    [i as f32 * 0.25, unit() * 6., unit() * 6.],
                    [unit() * 2., unit(), unit()],
                    0,
                )
            })
            .collect();
        boxes[0] = make_bounds([0.; 3], [1.; 3], 1);
        boxes[354] = make_bounds([2.; 3], [1.; 3], 0);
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
