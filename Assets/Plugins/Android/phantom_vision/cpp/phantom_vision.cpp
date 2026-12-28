#include "phantom_vision.h"

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstring>
#include <mutex>
#include <vector>

#if defined(__ARM_NEON) || defined(__ARM_NEON__)
#include <arm_neon.h>
#define PV_HAS_NEON 1
#else
#define PV_HAS_NEON 0
#endif

#if defined(__ANDROID__)
#include <jni.h>
#endif

namespace {

constexpr int kWorkW = 256;
constexpr int kWorkH = 192;
constexpr int kMaxTargets = 8;
constexpr int kRingSlots = 3; // lock-free triple buffer (SPSC)

struct KalmanBox {
    int32_t id = 0;
    bool active = false;
    float x = 0.5f, y = 0.5f, w = 0.15f, h = 0.45f;
    float vx = 0.f, vy = 0.f;
    float p_pos = 0.08f;
    float p_vel = 0.25f;
    float conf = 0.f;
    int32_t team = -1;
    int64_t last_seen_ns = 0;

    void predict(float dt) {
        if (dt <= 0.f || dt > 0.5f) return;
        x += vx * dt;
        y += vy * dt;
        p_pos += p_vel * dt + 0.008f;
        p_vel += 0.02f;
    }

    void update(float mx, float my, float mw, float mh, float dt, float mconf, int32_t mteam, int64_t ts) {
        const float r_meas = 0.04f;
        const float k = p_pos / (p_pos + r_meas);
        float new_vx = (dt > 0.005f) ? (mx - x) / dt : vx;
        x += k * (mx - x);
        y += k * (my - y);
        w += 0.35f * (mw - w);
        h += 0.35f * (mh - h);
        vx = 0.65f * vx + 0.35f * std::max(-2.5f, std::min(2.5f, new_vx));
        vy = 0.65f * vy + 0.35f * std::max(-2.5f, std::min(2.5f, (dt > 0.005f) ? (my - y) / dt : vy));
        p_pos *= (1.f - k);
        p_vel = std::min(1.0f, p_vel * 0.85f + 0.01f);
        conf = 0.6f * conf + 0.4f * mconf;
        if (mteam >= 0) team = mteam;
        last_seen_ns = ts;
        active = true;
    }
};

struct Snapshot {
    PvTarget targets[kMaxTargets];
    int32_t count = 0;
    PvOcclusionInfo occlusion{};
    int64_t timestamp_ns = 0;
    PvStats stats{};
};

struct EngineState {
    std::atomic<bool> initialized{false};
    std::atomic<int32_t> thermal_tier{0};
    std::atomic<int32_t> low_memory{0};
    std::atomic<int32_t> publish_index{0};
    std::atomic<int32_t> frames_processed{0};

    // Idea 7: IMU accumulators (atomic bit-safe via mutex for tiny structs)
    std::mutex imu_mtx;
    float pending_yaw_deg = 0.f;
    float pending_pitch_deg = 0.f;

    // Team color references (Idea 8)
    std::mutex cfg_mtx;
    float ref_height_m = 1.72f;
    float alpha_hue = 210.f; // blue-ish default
    float bravo_hue = 8.f;   // red-ish default
    float hue_tol = 28.f;

    // Optional external INT8 detector (Idea 3: TFLite / ncnn)
    PvExternalDetectorFn ext_detector = nullptr;
    void* ext_ctx = nullptr;

    // Phase 3: optional external segmentation/depth obstacle hook
    PvExternalObstacleFn ext_obs = nullptr;
    void* ext_obs_ctx = nullptr;

    // Short-lived IMU-compensated cover cache (0.8s)
    PvOcclusionInfo cached_occ{};
    int64_t cached_occ_ns = 0;
    float cached_occ_yaw_shift = 0.f;
    float cached_occ_pitch_shift = 0.f;

    // Working buffers owned by vision worker caller
    std::vector<uint8_t> cur_gray;
    std::vector<uint8_t> prev_gray;
    std::vector<uint8_t> diff_mask;
    int64_t last_frame_ns = 0;
    int32_t next_id = 1;
    KalmanBox tracks[kMaxTargets];

    // Triple-buffered lock-free snapshots (Idea 4)
    Snapshot ring[kRingSlots];
};

EngineState g_state;

// Idea 2: ARM NEON accelerated downscale (with portable scalar fallback).
float downscale_gray(const uint8_t* src, int src_w, int src_h, int stride, uint8_t* dst) {
    uint64_t luma_sum = 0;
    for (int dy = 0; dy < kWorkH; ++dy) {
        const int sy = (dy * src_h) / kWorkH;
        const uint8_t* row = src + static_cast<size_t>(sy) * stride;
        uint8_t* out = dst + static_cast<size_t>(dy) * kWorkW;

        int dx = 0;
#if PV_HAS_NEON
        const int step_x = std::max(1, src_w / kWorkW);
        if (step_x == 2 && src_w >= kWorkW * 2) {
            uint32x4_t acc = vdupq_n_u32(0);
            for (; dx + 8 <= kWorkW; dx += 8) {
                uint8x8x2_t pair = vld2_u8(row + dx * 2);
                vst1_u8(out + dx, pair.val[0]);
                uint16x8_t w16 = vmovl_u8(pair.val[0]);
                acc = vaddq_u32(acc, vaddl_u16(vget_low_u16(w16), vget_high_u16(w16)));
            }
            uint32_t tmp[4];
            vst1q_u32(tmp, acc);
            luma_sum += tmp[0] + tmp[1] + tmp[2] + tmp[3];
        }
#endif
        for (; dx < kWorkW; ++dx) {
            const int sx = (dx * src_w) / kWorkW;
            const uint8_t v = row[sx];
            out[dx] = v;
            luma_sum += v;
        }
    }
    return static_cast<float>(luma_sum) / static_cast<float>(kWorkW * kWorkH);
}

// Idea 2: frame diff motion mask using NEON vabdq_u8 when available.
void compute_frame_diff(const uint8_t* cur, const uint8_t* prev, uint8_t* mask, int count, uint8_t thresh) {
    int i = 0;
#if PV_HAS_NEON
    const uint8x16_t thr = vdupq_n_u8(thresh);
    for (; i + 16 <= count; i += 16) {
        uint8x16_t a = vld1q_u8(cur + i);
        uint8x16_t b = vld1q_u8(prev + i);
        uint8x16_t d = vabdq_u8(a, b);
        uint8x16_t m = vcgtq_u8(d, thr);
        vst1q_u8(mask + i, m);
    }
#endif
    for (; i < count; ++i) {
        int d = std::abs(static_cast<int>(cur[i]) - static_cast<int>(prev[i]));
        mask[i] = (d > thresh) ? 255 : 0;
    }
}

// Idea 8: lightweight HSV hue matcher on upper-torso region of candidate box.
int32_t classify_team_hsv(const uint8_t* y_ptr, const uint8_t* u_ptr, const uint8_t* v_ptr,
                          int32_t w, int32_t h, int32_t y_stride, int32_t uv_stride, int32_t uv_px_stride,
                          float bx, float by, float bw, float bh,
                          float alpha_hue, float bravo_hue, float tol) {
    if (!u_ptr || !v_ptr || uv_stride <= 0 || uv_px_stride <= 0) return -1;
    const int x0 = std::max(0, static_cast<int>((bx - bw * 0.25f) * w));
    const int x1 = std::min(w - 1, static_cast<int>((bx + bw * 0.25f) * w));
    const int y0 = std::max(0, static_cast<int>((by - bh * 0.22f) * h));
    const int y1 = std::min(h - 1, static_cast<int>((by + bh * 0.08f) * h));
    if (x1 <= x0 || y1 <= y0) return -1;

    int alpha_votes = 0;
    int bravo_votes = 0;
    const int step = std::max(2, (x1 - x0) / 10);

    auto hue_dist = [](float a, float b) -> float {
        float d = std::fabs(a - b);
        return (d > 180.f) ? (360.f - d) : d;
    };

    for (int py = y0; py <= y1; py += step) {
        for (int px = x0; px <= x1; px += step) {
            const float Y = static_cast<float>(y_ptr[py * y_stride + px]);
            const int uv_off = (py / 2) * uv_stride + (px / 2) * uv_px_stride;
            const float U = static_cast<float>(u_ptr[uv_off]) - 128.f;
            const float V = static_cast<float>(v_ptr[uv_off]) - 128.f;
            const float r = std::max(0.f, std::min(255.f, Y + 1.402f * V));
            const float g = std::max(0.f, std::min(255.f, Y - 0.344136f * U - 0.714136f * V));
            const float b = std::max(0.f, std::min(255.f, Y + 1.772f * U));
            const float mx = std::max({r, g, b});
            const float mn = std::min({r, g, b});
            const float delta = mx - mn;
            if (mx < 35.f || delta / std::max(1.f, mx) < 0.25f) continue;

            float hue = 0.f;
            if (mx == r) hue = 60.f * std::fmod((g - b) / delta, 6.f);
            else if (mx == g) hue = 60.f * ((b - r) / delta + 2.f);
            else hue = 60.f * ((r - g) / delta + 4.f);
            if (hue < 0.f) hue += 360.f;

            if (hue_dist(hue, alpha_hue) <= tol) alpha_votes++;
            else if (hue_dist(hue, bravo_hue) <= tol) bravo_votes++;
        }
    }
    if (alpha_votes < 4 && bravo_votes < 4) return -1;
    return (bravo_votes > alpha_votes) ? 1 : 0;
}

// Idea 6: pinhole camera distance estimation using player body height.
float estimate_distance_m(float norm_box_h, int32_t frame_h, float focal_px, float ref_height_m) {
    const float h_px = norm_box_h * static_cast<float>(frame_h);
    if (h_px < 12.f || focal_px <= 1.f) return 0.f;
    const float z = (focal_px * ref_height_m) / h_px;
    return std::max(0.6f, std::min(40.f, z));
}

// Built-in lightweight upright-motion blob fallback (used when no external INT8 model is registered).
int detect_motion_candidates(const uint8_t* mask, PvTarget* out, int max_out) {
    constexpr int kCols = 16;
    constexpr int kRows = 12;
    const int cw = kWorkW / kCols;
    const int ch = kWorkH / kRows;
    int col_hits[kCols]{};
    int col_min_r[kCols];
    int col_max_r[kCols];
    for (int c = 0; c < kCols; ++c) { col_min_r[c] = kRows; col_max_r[c] = -1; }

    for (int r = 0; r < kRows; ++r) {
        for (int c = 0; c < kCols; ++c) {
            int hits = 0;
            for (int y = r * ch; y < (r + 1) * ch; ++y) {
                const uint8_t* row = mask + y * kWorkW;
                for (int x = c * cw; x < (c + 1) * cw; ++x) {
                    if (row[x]) hits++;
                }
            }
            if (hits > (cw * ch) / 7) {
                col_hits[c]++;
                col_min_r[c] = std::min(col_min_r[c], r);
                col_max_r[c] = std::max(col_max_r[c], r);
            }
        }
    }

    int count = 0;
    int c = 0;
    while (c < kCols && count < max_out) {
        if (col_hits[c] < 3) { c++; continue; }
        int start = c;
        int min_r = col_min_r[c], max_r = col_max_r[c];
        while (c + 1 < kCols && col_hits[c + 1] >= 2) {
            c++;
            min_r = std::min(min_r, col_min_r[c]);
            max_r = std::max(max_r, col_max_r[c]);
        }
        int end = c;
        c++;

        const float bw = static_cast<float>(end - start + 1) / kCols;
        const float bh = static_cast<float>(max_r - min_r + 1) / kRows;
        if (bh < 0.22f || bh < bw * 1.15f) continue; // upright silhouette filter

        PvTarget t{};
        t.x = (static_cast<float>(start + end + 1) * 0.5f) / kCols;
        t.y = (static_cast<float>(min_r + max_r + 1) * 0.5f) / kRows;
        t.w = bw;
        t.h = bh;
        t.confidence = std::min(0.85f, 0.35f + bh * 0.5f);
        t.team_tag = -1;
        out[count++] = t;
    }
    return count;
}

int32_t compute_target_hz(int32_t tier, int32_t low_mem, float infer_ms) {
    if (low_mem || tier >= 2) return 6;
    if (tier == 1 || infer_ms > 45.f) return 10;
    return 15;
}

// Phase 3: center-reticle blur (Laplacian variance proxy), edge density & material heuristic.
// Used immediately when no external BiSeNetV2/MiDaS INT8 model is registered.
PvOcclusionInfo analyze_obstacle_heuristic(
    const uint8_t* gray, const uint8_t* u_ptr, const uint8_t* v_ptr,
    int32_t src_w, int32_t src_h, int32_t uv_stride, int32_t uv_px_stride,
    float avg_luma, const KalmanBox* tracks, int32_t track_count, int64_t ts_ns) {
    PvOcclusionInfo occ{};
    occ.kind = PV_OBS_OPEN;
    occ.confidence = 0.f;
    occ.estimated_dist_m = 0.f;
    occ.frame_age_ms = 0.f;

    // Sample a center patch around the reticle (40x40 on 256x192 work buffer).
    const int cx = kWorkW / 2;
    const int cy = kWorkH / 2;
    const int half = 20;
    const int x0 = std::max(1, cx - half);
    const int x1 = std::min(kWorkW - 2, cx + half);
    const int y0 = std::max(1, cy - half);
    const int y1 = std::min(kWorkH - 2, cy + half);

    double lap_sum = 0.0;
    double gx_sum = 0.0;
    double gy_sum = 0.0;
    double luma_sum = 0.0;
    double luma_sq = 0.0;
    double strong_horiz_rows = 0.0;
    int samples = 0;

    for (int y = y0; y <= y1; ++y) {
        double row_gy = 0.0;
        int row_n = 0;
        for (int x = x0; x <= x1; ++x) {
            const int c = static_cast<int>(gray[y * kWorkW + x]);
            const int l = static_cast<int>(gray[y * kWorkW + x - 1]);
            const int r = static_cast<int>(gray[y * kWorkW + x + 1]);
            const int u = static_cast<int>(gray[(y - 1) * kWorkW + x]);
            const int d = static_cast<int>(gray[(y + 1) * kWorkW + x]);
            const int gx = std::abs(r - l);
            const int gy = std::abs(d - u);
            const int lap = std::abs(4 * c - l - r - u - d);
            gx_sum += gx;
            gy_sum += gy;
            lap_sum += lap;
            luma_sum += c;
            luma_sq += static_cast<double>(c) * c;
            row_gy += gy;
            row_n++;
            samples++;
        }
        if (row_n > 0 && (row_gy / row_n) > 22.0) strong_horiz_rows += 1.0;
    }

    if (samples <= 0) return occ;
    const float mean = static_cast<float>(luma_sum / samples);
    const float var = std::max(0.f, static_cast<float>(luma_sq / samples) - mean * mean);
    const float std_luma = std::sqrt(var);
    const float blur = static_cast<float>(lap_sum / samples);
    const float mean_gx = static_cast<float>(gx_sum / samples);
    const float mean_gy = static_cast<float>(gy_sum / samples);
    const float edge_density = (mean_gx + mean_gy) * 0.5f;

    occ.blur_score = blur;
    occ.edge_density = edge_density;

    // Gate out dark / badly blurred frames so we never falsely block valid shots.
    if (avg_luma < 22.f || blur < 2.0f) {
        occ.confidence = 0.10f;
        return occ;
    }

    // Optional chroma summary at reticle center from UV planes (if present).
    float avg_sat = 0.f;
    float avg_u = 128.f;
    float avg_v = 128.f;
    if (u_ptr && v_ptr && uv_stride > 0 && uv_px_stride > 0 && src_w > 0 && src_h > 0) {
        double su = 0.0, sv = 0.0, ss = 0.0;
        int cn = 0;
        for (int dy = -2; dy <= 2; ++dy) {
            for (int dx = -2; dx <= 2; ++dx) {
                const int px = std::max(0, std::min(src_w - 1, src_w / 2 + dx * 4));
                const int py = std::max(0, std::min(src_h - 1, src_h / 2 + dy * 4));
                const int off = (py / 2) * uv_stride + (px / 2) * uv_px_stride;
                const float uu = static_cast<float>(u_ptr[off]);
                const float vv = static_cast<float>(v_ptr[off]);
                su += uu; sv += vv;
                ss += std::sqrt((uu - 128.f) * (uu - 128.f) + (vv - 128.f) * (vv - 128.f));
                cn++;
            }
        }
        if (cn > 0) {
            avg_u = static_cast<float>(su / cn);
            avg_v = static_cast<float>(sv / cn);
            avg_sat = static_cast<float>(ss / cn);
        }
    }

    // Check if any active person track overlaps the center reticle and is clipped by a lower horizontal edge.
    bool person_at_center = false;
    bool person_lower_clipped = false;
    for (int i = 0; i < track_count; ++i) {
        const KalmanBox& tr = tracks[i];
        if (!tr.active || (ts_ns - tr.last_seen_ns) > 450000000LL) continue;
        if (std::fabs(tr.x - 0.5f) <= tr.w * 0.65f && std::fabs(tr.y - 0.5f) <= tr.h * 0.65f) {
            person_at_center = true;
            // Upright standing person typically has h/w >= 2.0; shorter aspect with strong horizontal edge = occluded behind cover.
            if (tr.h / std::max(0.05f, tr.w) < 1.85f && strong_horiz_rows >= 1.0) {
                person_lower_clipped = true;
            }
            break;
        }
    }

    // Heuristic material classification (replaced cleanly when external INT8 segmentation model is hooked).
    const float horiz_ratio = mean_gy / std::max(1.0f, mean_gx);
    const bool sharp_quality = (blur >= 8.0f && avg_luma >= 35.f);

    if (person_at_center && !person_lower_clipped && edge_density < 24.f) {
        occ.kind = PV_OBS_PERSON;
        occ.confidence = sharp_quality ? 0.78f : 0.45f;
        occ.is_occluded = 0;
        return occ;
    }

    // Foliage: very high texture energy + green-biased chroma (low V, moderate/low U).
    if (avg_sat > 14.f && avg_v < 118.f && avg_u < 126.f && edge_density > 18.f) {
        occ.kind = PV_OBS_FOLIAGE;
        occ.confidence = std::min(0.85f, 0.45f + avg_sat * 0.015f);
        occ.is_occluded = 0;
        occ.estimated_dist_m = 4.5f;
        return occ;
    }

    // Vehicle metal: strong horizontal hood/roof edge or specular contrast + low/mid saturation.
    if ((person_lower_clipped && strong_horiz_rows >= 1.0) ||
        (horiz_ratio > 1.35f && strong_horiz_rows >= 2.0 && std_luma > 28.f)) {
        occ.kind = PV_OBS_VEHICLE_METAL;
        occ.confidence = sharp_quality ? (person_lower_clipped ? 0.86f : 0.74f) : 0.42f;
        occ.is_occluded = 1;
        occ.estimated_dist_m = person_lower_clipped ? 3.5f : 5.0f;
        return occ;
    }

    // Glass: bright high-luma flat surface with sharp boundary reflections.
    if (mean > 175.f && std_luma < 22.f && edge_density > 8.f) {
        occ.kind = PV_OBS_VEHICLE_GLASS;
        occ.confidence = sharp_quality ? 0.68f : 0.40f;
        occ.is_occluded = 1;
        occ.estimated_dist_m = 4.0f;
        return occ;
    }

    // Wood / furniture: warm chroma (V > 134, U < 122) with moderate edge texture.
    if (avg_sat > 12.f && avg_v > 134.f && avg_u < 122.f && std_luma > 10.f) {
        occ.kind = PV_OBS_WOOD_FURNITURE;
        occ.confidence = sharp_quality ? 0.70f : 0.40f;
        occ.is_occluded = 1;
        occ.estimated_dist_m = 3.0f;
        return occ;
    }

    // Concrete / brick wall: low saturation, uniform-to-medium texture covering center reticle.
    if (avg_sat < 14.f && std_luma < 24.f && mean >= 50.f && mean <= 185.f && !person_at_center) {
        occ.kind = PV_OBS_WALL_CONCRETE;
        occ.confidence = sharp_quality ? 0.72f : 0.38f;
        occ.is_occluded = 1;
        occ.estimated_dist_m = 2.8f;
        return occ;
    }

    return occ;
}

} // namespace

extern "C" {

void pv_init(float ref_height_m) {
    std::lock_guard<std::mutex> lk(g_state.cfg_mtx);
    g_state.ref_height_m = (ref_height_m > 1.40f && ref_height_m < 2.00f) ? ref_height_m : 1.72f;
    g_state.cur_gray.assign(kWorkW * kWorkH, 0);
    g_state.prev_gray.assign(kWorkW * kWorkH, 0);
    g_state.diff_mask.assign(kWorkW * kWorkH, 0);
    g_state.last_frame_ns = 0;
    g_state.frames_processed.store(0, std::memory_order_release);
    g_state.initialized.store(true, std::memory_order_release);
}

void pv_shutdown() {
    g_state.initialized.store(false, std::memory_order_release);
    g_state.cur_gray.clear();
    g_state.prev_gray.clear();
    g_state.diff_mask.clear();
}

void pv_set_team_colors(float alpha_hue_deg, float bravo_hue_deg, float hue_tolerance_deg) {
    std::lock_guard<std::mutex> lk(g_state.cfg_mtx);
    g_state.alpha_hue = alpha_hue_deg;
    g_state.bravo_hue = bravo_hue_deg;
    g_state.hue_tol = std::max(8.f, std::min(60.f, hue_tolerance_deg));
}

void pv_set_thermal_tier(int32_t tier, int32_t low_memory) {
    g_state.thermal_tier.store(std::max(0, std::min(2, tier)), std::memory_order_relaxed);
    g_state.low_memory.store(low_memory ? 1 : 0, std::memory_order_relaxed);
}

void pv_set_ref_height(float ref_height_m) {
    if (ref_height_m <= 1.40f || ref_height_m >= 2.00f) return;
    std::lock_guard<std::mutex> lk(g_state.cfg_mtx);
    g_state.ref_height_m = ref_height_m;
}

void pv_register_external_detector(PvExternalDetectorFn fn, void* user_ctx) {
    std::lock_guard<std::mutex> lk(g_state.cfg_mtx);
    g_state.ext_detector = fn;
    g_state.ext_ctx = user_ctx;
}

void pv_register_external_obstacle_analyzer(PvExternalObstacleFn fn, void* user_ctx) {
    std::lock_guard<std::mutex> lk(g_state.cfg_mtx);
    g_state.ext_obs = fn;
    g_state.ext_obs_ctx = user_ctx;
}

void pv_submit_imu(float yaw_delta_deg, float pitch_delta_deg, int64_t /*timestamp_ns*/) {
    std::lock_guard<std::mutex> lk(g_state.imu_mtx);
    g_state.pending_yaw_deg += yaw_delta_deg;
    g_state.pending_pitch_deg += pitch_delta_deg;
}

void pv_submit_yuv_plane(const uint8_t* y_ptr, const uint8_t* u_ptr, const uint8_t* v_ptr,
                         int32_t uv_stride, int32_t uv_pixel_stride, const PvFrameMeta* meta) {
    if (!g_state.initialized.load(std::memory_order_acquire) || !y_ptr || !meta) return;
    if (meta->width <= 0 || meta->height <= 0 || meta->row_stride < meta->width) return;

    const auto t0 = std::chrono::steady_clock::now();

    // Adaptive rate gate (Idea 10)
    const int32_t tier = g_state.thermal_tier.load(std::memory_order_relaxed);
    const int32_t low_mem = g_state.low_memory.load(std::memory_order_relaxed);
    const int64_t dt_ns = (g_state.last_frame_ns > 0) ? (meta->timestamp_ns - g_state.last_frame_ns) : 66000000LL;
    const float dt = std::max(0.008f, std::min(0.5f, static_cast<float>(dt_ns) * 1e-9f));
    g_state.last_frame_ns = meta->timestamp_ns;

    // Copy IMU delta since previous frame (Idea 7)
    float imu_yaw = 0.f, imu_pitch = 0.f;
    {
        std::lock_guard<std::mutex> lk(g_state.imu_mtx);
        imu_yaw = g_state.pending_yaw_deg;
        imu_pitch = g_state.pending_pitch_deg;
        g_state.pending_yaw_deg = 0.f;
        g_state.pending_pitch_deg = 0.f;
    }

    float ref_h, alpha_h, bravo_h, hue_tol;
    PvExternalDetectorFn ext_fn = nullptr;
    void* ext_ctx = nullptr;
    PvExternalObstacleFn ext_obs_fn = nullptr;
    void* ext_obs_ctx = nullptr;
    {
        std::lock_guard<std::mutex> lk(g_state.cfg_mtx);
        ref_h = (meta->ref_height_m > 1.40f && meta->ref_height_m < 2.00f) ? meta->ref_height_m : g_state.ref_height_m;
        alpha_h = g_state.alpha_hue;
        bravo_h = g_state.bravo_hue;
        hue_tol = g_state.hue_tol;
        ext_fn = g_state.ext_detector;
        ext_ctx = g_state.ext_ctx;
        ext_obs_fn = g_state.ext_obs;
        ext_obs_ctx = g_state.ext_obs_ctx;
    }

    // Idea 2: NEON downscale + frame diff
    const float avg_luma = downscale_gray(y_ptr, meta->width, meta->height, meta->row_stride, g_state.cur_gray.data());
    compute_frame_diff(g_state.cur_gray.data(), g_state.prev_gray.data(), g_state.diff_mask.data(), kWorkW * kWorkH, 22);
    std::swap(g_state.cur_gray, g_state.prev_gray);

    // Idea 3: call registered INT8 detector (ncnn / TFLite XNNPACK), else fallback upright motion detector
    PvTarget dets[kMaxTargets]{};
    int det_count = 0;
    if (ext_fn) {
        det_count = ext_fn(g_state.prev_gray.data(), kWorkW, kWorkH, dets, kMaxTargets, ext_ctx);
    } else if (tier < 2 || avg_luma > 25.f) {
        det_count = detect_motion_candidates(g_state.diff_mask.data(), dets, kMaxTargets);
    }

    // Shift existing Kalman tracks using IMU rotation compensation (Idea 7) + predict (Idea 5 & 9)
    const float shift_x = -imu_yaw / 60.f;
    const float shift_y = imu_pitch / 45.f;
    for (auto& tr : g_state.tracks) {
        if (!tr.active) continue;
        tr.x += shift_x;
        tr.y += shift_y;
        tr.predict(dt);
        if (meta->timestamp_ns - tr.last_seen_ns > 450000000LL) tr.active = false;
    }

    // Associate detections -> Kalman tracks + HSV team classification (Idea 8 & 9)
    for (int i = 0; i < det_count; ++i) {
        const PvTarget& d = dets[i];
        int best = -1;
        float best_dist = 0.18f;
        for (int j = 0; j < kMaxTargets; ++j) {
            if (!g_state.tracks[j].active) continue;
            const float dx = g_state.tracks[j].x - d.x;
            const float dy = g_state.tracks[j].y - d.y;
            const float dist = std::sqrt(dx * dx + dy * dy);
            if (dist < best_dist) { best_dist = dist; best = j; }
        }
        if (best < 0) {
            for (int j = 0; j < kMaxTargets; ++j) {
                if (!g_state.tracks[j].active) { best = j; g_state.tracks[j].id = g_state.next_id++; break; }
            }
        }
        if (best >= 0) {
            int32_t team = d.team_tag;
            if (team < 0 && u_ptr && v_ptr) {
                team = classify_team_hsv(y_ptr, u_ptr, v_ptr, meta->width, meta->height,
                                         meta->row_stride, uv_stride, uv_pixel_stride,
                                         d.x, d.y, d.w, d.h, alpha_h, bravo_h, hue_tol);
            }
            g_state.tracks[best].update(d.x, d.y, d.w, d.h, dt, d.confidence, team, meta->timestamp_ns);
        }
    }

    // Phase 3: analyze obstacle/cover at center reticle (external segmentation/depth hook or built-in heuristic)
    PvOcclusionInfo occ{};
    if (ext_obs_fn) {
        ext_obs_fn(g_state.prev_gray.data(), kWorkW, kWorkH, &occ, ext_obs_ctx);
    } else {
        occ = analyze_obstacle_heuristic(
            g_state.prev_gray.data(), u_ptr, v_ptr,
            meta->width, meta->height, uv_stride, uv_pixel_stride,
            avg_luma, g_state.tracks, kMaxTargets, meta->timestamp_ns);
    }

    // Short-lived IMU-compensated cache (0.8s): prevent cover flicker during small hand shake.
    if (occ.is_occluded && occ.confidence >= 0.65f) {
        g_state.cached_occ = occ;
        g_state.cached_occ_ns = meta->timestamp_ns;
        g_state.cached_occ_yaw_shift = 0.f;
        g_state.cached_occ_pitch_shift = 0.f;
    } else if (g_state.cached_occ_ns > 0 && occ.kind == PV_OBS_OPEN) {
        g_state.cached_occ_yaw_shift += std::fabs(imu_yaw);
        g_state.cached_occ_pitch_shift += std::fabs(imu_pitch);
        const int64_t age_ns = meta->timestamp_ns - g_state.cached_occ_ns;
        if (age_ns >= 0 && age_ns <= 800000000LL &&
            g_state.cached_occ_yaw_shift < 4.0f && g_state.cached_occ_pitch_shift < 3.0f &&
            occ.blur_score < 6.0f) {
            occ = g_state.cached_occ;
            occ.from_cache = 1;
            occ.frame_age_ms = static_cast<float>(age_ns) * 1e-6f;
        }
    }

    const auto t1 = std::chrono::steady_clock::now();
    const float infer_ms = std::chrono::duration<float, std::milli>(t1 - t0).count();

    // Publish into next lock-free ring slot (Idea 4)
    const int next_slot = (g_state.publish_index.load(std::memory_order_relaxed) + 1) % kRingSlots;
    Snapshot& snap = g_state.ring[next_slot];
    snap.count = 0;
    snap.occlusion = occ;
    snap.timestamp_ns = meta->timestamp_ns;
    for (const auto& tr : g_state.tracks) {
        if (!tr.active || snap.count >= kMaxTargets) continue;
        PvTarget& out = snap.targets[snap.count++];
        out.id = tr.id;
        out.x = std::max(0.f, std::min(1.f, tr.x));
        out.y = std::max(0.f, std::min(1.f, tr.y));
        out.w = tr.w;
        out.h = tr.h;
        out.distance_m = estimate_distance_m(tr.h, meta->height, meta->focal_length_px, ref_h);
        out.confidence = tr.conf;
        out.team_tag = tr.team;
        out.vx = tr.vx;
        out.vy = tr.vy;
    }

    const int32_t processed = g_state.frames_processed.fetch_add(1, std::memory_order_relaxed) + 1;
    snap.stats.target_hz = compute_target_hz(tier, low_mem, infer_ms);
    snap.stats.thermal_tier = tier;
    snap.stats.last_infer_ms = infer_ms;
    snap.stats.avg_luma = avg_luma;
    snap.stats.target_count = snap.count;
    snap.stats.frames_processed = processed;

    g_state.publish_index.store(next_slot, std::memory_order_release);
}

int32_t pv_get_latest_targets(PvTarget* out_targets, int32_t max_count, PvStats* out_stats) {
    const int slot = g_state.publish_index.load(std::memory_order_acquire);
    const Snapshot& snap = g_state.ring[slot];
    if (out_stats) *out_stats = snap.stats;
    if (!out_targets || max_count <= 0) return snap.count;
    const int n = std::min(snap.count, max_count);
    std::memcpy(out_targets, snap.targets, static_cast<size_t>(n) * sizeof(PvTarget));
    return n;
}

int32_t pv_get_occlusion(PvOcclusionInfo* out_occ) {
    const int slot = g_state.publish_index.load(std::memory_order_acquire);
    const Snapshot& snap = g_state.ring[slot];
    if (out_occ) *out_occ = snap.occlusion;
    return snap.occlusion.is_occluded;
}

} // extern "C"

#if defined(__ANDROID__)
extern "C" JNIEXPORT void JNICALL
Java_com_shootar_phantom_PhantomVisionBridge_nativeInit(JNIEnv*, jclass, jfloat refHeightM) {
    pv_init(refHeightM);
}

extern "C" JNIEXPORT void JNICALL
Java_com_shootar_phantom_PhantomVisionBridge_nativeShutdown(JNIEnv*, jclass) {
    pv_shutdown();
}

extern "C" JNIEXPORT void JNICALL
Java_com_shootar_phantom_PhantomVisionBridge_nativeSetThermalTier(JNIEnv*, jclass, jint tier, jint lowMem) {
    pv_set_thermal_tier(tier, lowMem);
}

extern "C" JNIEXPORT void JNICALL
Java_com_shootar_phantom_PhantomVisionBridge_nativeSetTeamColors(JNIEnv*, jclass, jfloat alphaHue, jfloat bravoHue, jfloat tol) {
    pv_set_team_colors(alphaHue, bravoHue, tol);
}

extern "C" JNIEXPORT void JNICALL
Java_com_shootar_phantom_PhantomVisionBridge_nativeSubmitImu(JNIEnv*, jclass, jfloat yawDelta, jfloat pitchDelta, jlong tsNs) {
    pv_submit_imu(yawDelta, pitchDelta, static_cast<int64_t>(tsNs));
}

// Idea 1: zero-copy direct ByteBuffer plane ingestion from Camera2 ImageReader.
extern "C" JNIEXPORT void JNICALL
Java_com_shootar_phantom_PhantomVisionBridge_nativeSubmitFrame(
    JNIEnv* env, jclass,
    jobject yBuf, jobject uBuf, jobject vBuf,
    jint width, jint height, jint yStride, jint uvStride, jint uvPixelStride,
    jint rotationDeg, jfloat focalPx, jfloat refHeightM, jlong tsNs) {
    auto* yPtr = static_cast<const uint8_t*>(yBuf ? env->GetDirectBufferAddress(yBuf) : nullptr);
    auto* uPtr = static_cast<const uint8_t*>(uBuf ? env->GetDirectBufferAddress(uBuf) : nullptr);
    auto* vPtr = static_cast<const uint8_t*>(vBuf ? env->GetDirectBufferAddress(vBuf) : nullptr);
    if (!yPtr) return;
    PvFrameMeta meta{};
    meta.width = width;
    meta.height = height;
    meta.row_stride = yStride;
    meta.rotation_deg = rotationDeg;
    meta.focal_length_px = focalPx;
    meta.ref_height_m = refHeightM;
    meta.timestamp_ns = static_cast<int64_t>(tsNs);
    pv_submit_yuv_plane(yPtr, uPtr, vPtr, uvStride, uvPixelStride, &meta);
}

extern "C" JNIEXPORT jint JNICALL
Java_com_shootar_phantom_PhantomVisionBridge_nativeGetOcclusionKind(JNIEnv*, jclass) {
    PvOcclusionInfo occ{};
    pv_get_occlusion(&occ);
    return occ.kind;
}

extern "C" JNIEXPORT jint JNICALL
Java_com_shootar_phantom_PhantomVisionBridge_nativeGetOcclusionSnapshot(JNIEnv* env, jclass, jfloatArray outFloats) {
    if (!outFloats || env->GetArrayLength(outFloats) < 5) return 0;
    PvOcclusionInfo occ{};
    int32_t blocked = pv_get_occlusion(&occ);
    jfloat buf[5] = { occ.confidence, occ.estimated_dist_m, occ.frame_age_ms, occ.blur_score, occ.edge_density };
    env->SetFloatArrayRegion(outFloats, 0, 5, buf);
    return (occ.kind & 0x0F) | (blocked ? 0x10 : 0) | (occ.from_cache ? 0x20 : 0);
}
#endif
