//! Build a visibility/LOD mask for all passes with one traversal of each mesh.
//! Coordinates match System.Numerics (row vectors, translation in row 3).
use rayon::prelude::*;
use std::slice;

type Plane = [f32; 4];
type Frustum = [Plane; 6];

#[repr(C)]
#[derive(Clone, Copy, PartialEq)]
pub struct Bounds {
    world: [[f32; 4]; 4],
    center: [f32; 3],
    extents: [f32; 3],
    lod: [f32; 3],
    flags: u32, // 1 = main, 2/4 = cast near/far shadows, 8 = distance-based LOD
}

#[repr(C)]
pub struct Views {
    frusta: [Frustum; 3],
    eye: [f32; 3],
}

const _: () = assert!(size_of::<Bounds>() == 104 && size_of::<Views>() == 300);

#[inline(always)]
fn dot(a: &[f32; 3], b: &Plane) -> f32 {
    a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
}

#[inline]
fn intersects(center: &[f32; 3], axes: &[[f32; 3]; 3], planes: &Frustum) -> bool {
    for plane in planes {
        let radius =
            dot(&axes[0], plane).abs() + dot(&axes[1], plane).abs() + dot(&axes[2], plane).abs();
        if dot(center, plane) + plane[3] + radius < -1e-5 {
            return false;
        }
    }
    true
}

fn classify(views: &Views, item: &Bounds) -> u8 {
    let m = &item.world;
    let [x, y, z] = item.center;
    let center: [f32; 3] =
        std::array::from_fn(|j| x * m[0][j] + y * m[1][j] + z * m[2][j] + m[3][j]);
    let mut mask = 0;
    if item.flags & 8 != 0 {
        let [medium, far, limit] = item.lod;
        let [dx, dy, dz] = std::array::from_fn(|j| center[j] - views.eye[j]);
        let distance = (dx * dx + dy * dy + dz * dz).sqrt();
        if limit > 0.0 && distance >= limit {
            return 0x80;
        }
        if distance >= medium.max(far) {
            mask = 16;
        } else if distance >= medium {
            mask = 8;
        }
    }

    // The half axes are shared by all three tests, including reflected or sheared objects.
    let axes = std::array::from_fn(|i| std::array::from_fn(|j| m[i][j] * item.extents[i]));
    for (i, planes) in views.frusta.iter().enumerate() {
        if (item.flags & (1 << i)) != 0 && intersects(&center, &axes, planes) {
            mask |= 1 << i;
        }
    }
    mask
}

/// # Safety
/// The caller provides one aligned Views, count aligned Bounds, a disjoint cache
/// of count Bounds and a disjoint count-byte mask buffer. The first valid entries
/// in both writable buffers must be results from the exact same views and eye.
#[no_mangle]
pub unsafe extern "C" fn cg_visibility(
    views: *const Views,
    items: *const Bounds,
    cache: *mut Bounds,
    output: *mut u8,
    count: usize,
    valid: usize,
) {
    if count == 0 || views.is_null() || items.is_null() || cache.is_null() || output.is_null() {
        return;
    }
    let views = &*views;
    let items = slice::from_raw_parts(items, count);
    let cache = slice::from_raw_parts_mut(cache, count);
    let output = slice::from_raw_parts_mut(output, count);
    process(views, items, cache, output, valid);
}

fn process(views: &Views, items: &[Bounds], cache: &mut [Bounds], output: &mut [u8], valid: usize) {
    const BLOCK: usize = 256;
    if items.len() >= 512 {
        if let Some(pool) = crate::workers() {
            return pool.install(|| {
                items
                    .par_chunks(BLOCK)
                    .zip(cache.par_chunks_mut(BLOCK))
                    .zip(output.par_chunks_mut(BLOCK))
                    .enumerate()
                    .for_each(|(block, ((src, dst), result))| {
                        sequential(views, src, dst, result, valid.saturating_sub(block * BLOCK))
                    })
            });
        }
    }
    sequential(views, items, cache, output, valid);
}

fn sequential(
    views: &Views,
    items: &[Bounds],
    cache: &mut [Bounds],
    output: &mut [u8],
    valid: usize,
) {
    for i in 0..items.len() {
        if i < valid && cache[i] == items[i] {
            continue;
        }
        cache[i] = items[i];
        output[i] = classify(views, &items[i]);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn workload(count: usize) -> (Views, Vec<Bounds>) {
        let planes = [
            [1., 0., 0., 60.],
            [-1., 0., 0., 60.],
            [0., 1., 0., 60.],
            [0., -1., 0., 60.],
            [0., 0., 1., 60.],
            [0., 0., -1., 60.],
        ];
        let views = Views {
            frusta: [planes; 3],
            eye: [0.; 3],
        };
        let items = (0..count)
            .map(|i| Bounds {
                world: [
                    [1., 0., 0., 0.],
                    [0., 1., 0., 0.],
                    [0., 0., 1., 0.],
                    [
                        (i % 173) as f32 - 86.,
                        (i % 101) as f32 - 50.,
                        (i % 149) as f32 - 74.,
                        1.,
                    ],
                ],
                center: [0.; 3],
                extents: [1.; 3],
                lod: [20., 45., 100.],
                flags: 15,
            })
            .collect();
        (views, items)
    }

    #[test]
    fn parallel_matches_serial_including_partial_cache_and_tail() {
        let (mut views, mut src) = workload(57351);
        let mut a = src.clone();
        let mut b = src.clone();
        let mut actual = vec![0; src.len()];
        let mut expected = actual.clone();
        for valid in [0, src.len(), 32771, 0] {
            if valid == 0 {
                views.eye[0] += 9.;
            }
            for item in src.iter_mut().step_by(997) {
                item.world[3][1] += 24.;
            }
            sequential(&views, &src, &mut a, &mut expected, valid);
            process(&views, &src, &mut b, &mut actual, valid);
            assert_eq!(expected, actual);
            assert!(a == b);
        }
    }

    #[test]
    #[ignore = "release performance measurement"]
    fn scale_visibility() {
        use std::time::Instant;
        for count in [10_000, 100_000, 1_000_000] {
            let (views, src) = workload(count);
            let mut cache = src.clone();
            let mut result = vec![0; count];
            for valid in [0, count] {
                for (label, run) in [
                    (
                        "serial",
                        sequential as fn(&Views, &[Bounds], &mut [Bounds], &mut [u8], usize),
                    ),
                    ("dispatch", process),
                ] {
                    let mut timings = vec![];
                    for i in 0..24 {
                        let start = Instant::now();
                        run(&views, &src, &mut cache, &mut result, valid);
                        if i >= 4 {
                            timings.push(start.elapsed());
                        }
                        std::hint::black_box((&result, &cache));
                    }
                    timings.sort_unstable();
                    println!(
                        "{count} bounds | cached={valid} | {label} median={:?} p95={:?}",
                        timings[10], timings[18]
                    );
                }
            }
        }
    }

    #[test]
    fn shadow_only_negative_scale_and_lod_thresholds() {
        let mut bounds = Bounds {
            world: [
                [-2., 0., 0., 0.],
                [0., 1., 0., 0.],
                [0., 0., 1., 0.],
                [3., 0., 0., 1.],
            ],
            center: [0.; 3],
            extents: [1.; 3],
            lod: [3., 4., 5.],
            flags: 15,
        };
        let mut views = Views {
            frusta: [[[0.; 4]; 6]; 3],
            eye: [0.; 3],
        };
        views.frusta[0][0] = [-1., 0., 0., 1.];
        assert_eq!(classify(&views, &bounds), 7 | 8);
        bounds.world[3][0] = 4.;
        assert_eq!(classify(&views, &bounds), 6 | 16);
        bounds.world[3][0] = 5.;
        assert_eq!(classify(&views, &bounds), 128);
        bounds.flags = 1;
        assert_eq!(classify(&views, &bounds), 0);
    }

    #[test]
    fn changing_one_instance_or_a_view_invalidates_cached_masks() {
        let mut views = Views {
            frusta: [[[0.; 4]; 6]; 3],
            eye: [0.; 3],
        };
        let mut items = [Bounds {
            world: [[0.; 4]; 4],
            center: [0.; 3],
            extents: [0.; 3],
            lod: [0.; 3],
            flags: 7,
        }; 3];
        let mut cached = items;
        let mut result = [0u8; 3];
        let mut run = |views: &Views, items: &[Bounds], valid: usize| {
            // SAFETY: separate stack buffers of length three.
            unsafe {
                cg_visibility(
                    views,
                    items.as_ptr(),
                    cached.as_mut_ptr(),
                    result.as_mut_ptr(),
                    3,
                    valid,
                )
            }
            result
        };
        views.frusta[0][0] = [-1., 0., 0., 1.];
        assert_eq!(run(&views, &items, 0), [7, 7, 7]);
        items[1].world[3][0] = 2.;
        items[2].flags = 1;
        assert_eq!(run(&views, &items, 3), [7, 6, 1]);
        views.frusta[0][0][3] = 3.;
        assert_eq!(run(&views, &items, 0), [7, 7, 1]);
    }

    #[test]
    fn null_pointers_do_not_crash() {
        let (views, items) = workload(4);
        let mut cache = items.clone();
        let mut output = [0x5Au8; 4];
        unsafe {
            cg_visibility(std::ptr::null(), items.as_ptr(), cache.as_mut_ptr(), output.as_mut_ptr(), 4, 0);
            cg_visibility(&views, std::ptr::null(), cache.as_mut_ptr(), output.as_mut_ptr(), 4, 0);
            cg_visibility(&views, items.as_ptr(), std::ptr::null_mut(), output.as_mut_ptr(), 4, 0);
            cg_visibility(&views, items.as_ptr(), cache.as_mut_ptr(), std::ptr::null_mut(), 4, 0);
            cg_visibility(std::ptr::null(), std::ptr::null(), std::ptr::null_mut(), std::ptr::null_mut(), 0, 0);
        }
        assert_eq!(output, [0x5Au8; 4]);
    }

    #[test]
    fn realistic_workload_parallel_matches_serial() {
        let (views, src) = workload(1024);
        let mut a = src.clone();
        let mut b = src.clone();
        let mut expected = vec![0u8; src.len()];
        let mut actual = vec![0u8; src.len()];
        sequential(&views, &src, &mut a, &mut expected, 0);
        process(&views, &src, &mut b, &mut actual, 0);
        assert_eq!(expected, actual);
        assert!(a == b);
    }
}
