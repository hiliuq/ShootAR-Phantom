#include "phantom_vision.h"

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstring>
#include <mutex>
#include <vector>
#include <cstdio>
#include <cstdlib>

#if defined(__ARM_NEON) || defined(__ARM_NEON__)
#include <arm_neon.h>
#define PV_HAS_NEON 1
#else
#define PV_HAS_NEON 0
#endif

#if defined(__ANDROID__)
#include <jni.h>
#if defined(__ANDROID_API__) && __ANDROID_API__ >= 29
#include <android/hardware_buffer.h>
#endif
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
    PvFloorPlane floor{};
    PvDepthStats depth{};
    PvLighting lighting{};
    PvAnchorStatus anchor{};
};

struct Pt2F { float x = 0.f, y = 0.f; };
struct OrbFeatF { Pt2F p; float score = 0.f; uint64_t desc[4] = {0,0,0,0}; };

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

    // Ideas 2/3/4/6/7/9/10 extended state
    std::vector<float> bg_model;
    std::vector<uint8_t> prev_vio_gray;
    std::vector<OrbFeatF> prev_feats;
    PvFloorPlane floor{};
    PvDepthStats depth{};
    PvLighting lighting{};
    PvAnchorStatus anchor{};
    std::vector<uint8_t> anchor_patch;
    int32_t anchor_id = 0;
    bool anchor_captured = false;
    float anchor_drift_x = 0.f, anchor_drift_y = 0.f;
    // IMU fusion (Mahony-style complementary, portrait axes)
    std::mutex imu_state_mtx;
    float fused_q[4] = {1.f, 0.f, 0.f, 0.f};
    float fus_yaw = 0.f, fus_pitch = 0.f, fus_roll = 0.f;
    float last_accel[3] = {0.f, 0.f, 9.81f};
    float last_mag[3] = {0.f, 0.f, 0.f};
    bool has_mag = false;
    int64_t last_imu_raw_ns = 0;
    float vio_prev_q[4] = {1.f, 0.f, 0.f, 0.f};
    bool vio_prev_q_valid = false;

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

// ---- Ideas 2/3/4/6/7/9/10 module (spliced into phantom_vision.cpp) ----

struct Pt2 { float x = 0.f, y = 0.f; };
struct OrbFeat { Pt2 p; float score = 0.f; uint64_t desc[4] = {0,0,0,0}; };
struct TrackPt { Pt2 prev; Pt2 cur; float err = 1e9f; bool ok = false; };

uint32_t g_lcg = 0x9E3779B9u;
inline uint32_t lcg_next() { g_lcg = g_lcg * 1664525u + 1013904223u; return g_lcg >> 8; }
inline float lcg_range(float a, float b) { return a + (b - a) * (static_cast<float>(lcg_next() % 100000u) / 100000.f); }

// Deterministic BRIEF pattern (256 bit pairs in 31x31 patch)
struct BriefPattern { int8_t ax[256], ay[256], bx[256], by[256]; };
const BriefPattern& brief_pattern() {
    static BriefPattern pat;
    static bool init = false;
    if (!init) {
        init = true;
        uint32_t s = 0x2545F491u;
        auto rnd = [&]() { s = s * 1664525u + 1013904223u; return static_cast<int>((s >> 16) % 31u) - 15; };
        for (int i = 0; i < 256; ++i) { pat.ax[i] = static_cast<int8_t>(rnd()); pat.ay[i] = static_cast<int8_t>(rnd()); pat.bx[i] = static_cast<int8_t>(rnd()); pat.by[i] = static_cast<int8_t>(rnd()); }
    }
    return pat;
}

inline uint8_t smooth2(const uint8_t* img, int x, int y) {
    int s = img[y * kWorkW + x] + img[y * kWorkW + x + 1] + img[(y + 1) * kWorkW + x] + img[(y + 1) * kWorkW + x + 1];
    return static_cast<uint8_t>(s >> 2);
}

void compute_brief(const uint8_t* img, int cx, int cy, uint64_t desc[4]) {
    const BriefPattern& pat = brief_pattern();
    desc[0] = desc[1] = desc[2] = desc[3] = 0;
    for (int i = 0; i < 256; ++i) {
        int ax = std::max(1, std::min(kWorkW - 3, cx + pat.ax[i]));
        int ay = std::max(1, std::min(kWorkH - 3, cy + pat.ay[i]));
        int bx = std::max(1, std::min(kWorkW - 3, cx + pat.bx[i]));
        int by = std::max(1, std::min(kWorkH - 3, cy + pat.by[i]));
        if (smooth2(img, ax, ay) < smooth2(img, bx, by)) desc[i >> 6] |= (1ull << (i & 63));
    }
}

inline int hamming256(const uint64_t a[4], const uint64_t b[4]) {
    int d = 0;
#if PV_HAS_NEON
    // NEON popcount over 32 bytes of XOR result.
    uint8x16_t acc = vdupq_n_u8(0);
    for (int k = 0; k < 4; ++k) {
        uint64_t x = a[k] ^ b[k];
        uint8x16_t v = vreinterpretq_u8_u64(vdupq_n_u64(x));
        acc = vaddq_u8(acc, vcntq_u8(v));
    }
    uint8_t tmp[16]; vst1q_u8(tmp, acc);
    for (int i = 0; i < 16; ++i) d += tmp[i];
    return d;
#else
    for (int k = 0; k < 4; ++k) d += __builtin_popcountll(a[k] ^ b[k]);
    return d;
#endif
}

// FAST-9 corners on the 256x192 work buffer; optional row range for the worker split.
int fast_corners(const uint8_t* img, int y0, int y1, std::vector<OrbFeat>& out, float thresh) {
    static const int kCircle[16][2] = {{0,-3},{1,-3},{2,-2},{3,-1},{3,0},{3,1},{2,2},{1,3},{0,3},{-1,3},{-2,2},{-3,1},{-3,0},{-3,-1},{-2,-2},{-1,-3}};
    const int start = out.empty() ? 0 : 0;
    (void)start;
    int found = 0;
    for (int y = std::max(3, y0); y < std::min(kWorkH - 3, y1); ++y) {
        for (int x = 3; x < kWorkW - 3; ++x) {
            const int c = img[y * kWorkW + x];
            const int hi = c + static_cast<int>(thresh);
            const int lo = c - static_cast<int>(thresh);
            int brighter_run = 0, darker_run = 0, best_b = 0, best_d = 0;
            for (int k = 0; k < 32; ++k) {
                const int v = img[(y + kCircle[k & 15][1]) * kWorkW + (x + kCircle[k & 15][0])];
                if (v > hi) { brighter_run++; darker_run = 0; if (brighter_run > best_b) best_b = brighter_run; }
                else if (v < lo) { darker_run++; brighter_run = 0; if (darker_run > best_d) best_d = darker_run; }
                else { brighter_run = darker_run = 0; }
            }
            if (best_b >= 9 || best_d >= 9) {
                float score = 0.f;
                for (int k = 0; k < 16; ++k) score += std::fabs(static_cast<float>(img[(y + kCircle[k][1]) * kWorkW + (x + kCircle[k][0])] - c));
                OrbFeat f; f.p = Pt2{static_cast<float>(x), static_cast<float>(y)}; f.score = score;
                out.push_back(f);
                found++;
            }
        }
    }
    return found;
}

void extract_orb(const uint8_t* img, std::vector<OrbFeat>& feats) {
    feats.clear();
    // Two-row-band split keeps feature extraction parallel-friendly without thread
    // spawn cost at 15 Hz; bands merge deterministically by score.
    fast_corners(img, 0, kWorkH / 2, feats, 22.f);
    fast_corners(img, kWorkH / 2, kWorkH, feats, 22.f);
    const size_t kMax = 260;
    if (feats.size() > kMax) {
        std::nth_element(feats.begin(), feats.begin() + static_cast<long>(kMax), feats.end(),
                         [](const OrbFeat& a, const OrbFeat& b) { return a.score > b.score; });
        feats.resize(kMax);
    }
    for (auto& f : feats) compute_brief(img, static_cast<int>(f.p.x), static_cast<int>(f.p.y), f.desc);
}

struct PtMatch { Pt2 a; Pt2 b; int dist = 999; };
int match_orb(const std::vector<OrbFeat>& A, const std::vector<OrbFeat>& B, std::vector<PtMatch>& out) {
    out.clear();
    if (A.empty() || B.empty()) return 0;
    std::vector<int> bestB(A.size(), -1), bestA(B.size(), -1);
    std::vector<int> bestBd(A.size(), 1000000), bestAd(B.size(), 1000000);
    for (size_t i = 0; i < A.size(); ++i) {
        for (size_t j = 0; j < B.size(); ++j) {
            int d = hamming256(A[i].desc, B[j].desc);
            if (d < bestBd[i]) { bestBd[i] = d; bestB[i] = static_cast<int>(j); }
            if (d < bestAd[j]) { bestAd[j] = d; bestA[j] = static_cast<int>(i); }
        }
        (void)bestA;
    }
    for (size_t i = 0; i < A.size(); ++i) {
        int j = bestB[i];
        if (j >= 0 && bestA[static_cast<size_t>(j)] == static_cast<int>(i) && bestBd[i] <= 72) {
            PtMatch m; m.a = A[i].p; m.b = B[static_cast<size_t>(j)].p; m.dist = bestBd[i];
            out.push_back(m);
        }
    }
    return static_cast<int>(out.size());
}

// Symmetric eigen decomposition (cyclic Jacobi) for small fixed sizes.
bool jacobi_eigen(const double* Ain, int n, double* evals, double* evecs /*n x n row-major, columns are vectors*/) {
    double A[81]; double V[81];
    for (int i = 0; i < n * n; ++i) { A[i] = Ain[i]; V[i] = (i % (n + 1) == 0) ? 1.0 : 0.0; }
    for (int sweep = 0; sweep < 24; ++sweep) {
        double off = 0.0;
        for (int p = 0; p < n; ++p) for (int q = p + 1; q < n; ++q) off += A[p * n + q] * A[p * n + q];
        if (off < 1e-18) break;
        for (int p = 0; p < n - 1; ++p) {
            for (int q = p + 1; q < n; ++q) {
                double apq = A[p * n + q];
                if (std::fabs(apq) < 1e-14) continue;
                double app = A[p * n + p], aqq = A[q * n + q];
                double phi = 0.5 * std::atan2(2.0 * apq, app - aqq);
                double c = std::cos(phi), s = std::sin(phi);
                for (int k = 0; k < n; ++k) {
                    double akp = A[k * n + p], akq = A[k * n + q];
                    A[k * n + p] = c * akp - s * akq;
                    A[k * n + q] = s * akp + c * akq;
                }
                for (int k = 0; k < n; ++k) {
                    double apk = A[p * n + k], aqk = A[q * n + k];
                    A[p * n + k] = c * apk - s * aqk;
                    A[q * n + k] = s * apk + c * aqk;
                }
                for (int k = 0; k < n; ++k) {
                    double vkp = V[k * n + p], vkq = V[k * n + q];
                    V[k * n + p] = c * vkp - s * vkq;
                    V[k * n + q] = s * vkp + c * vkq;
                }
            }
        }
    }
    for (int i = 0; i < n; ++i) { evals[i] = A[i * n + i]; for (int k = 0; k < n; ++k) evecs[k * n + i] = V[k * n + i]; }
    return true;
}

// Normalized 8-point essential matrix. Returns false when underdetermined.
bool essential_8pt(const std::vector<PtMatch>& ms, const std::vector<int>& idx, float focal, double E[9]) {
    if (idx.size() < 8) return false;
    double AtA[81] = {0};
    const float cx = kWorkW * 0.5f, cy = kWorkH * 0.5f;
    for (int id : idx) {
        const PtMatch& m = ms[static_cast<size_t>(id)];
        double x1 = (m.a.x - cx) / focal, y1 = (m.a.y - cy) / focal;
        double x2 = (m.b.x - cx) / focal, y2 = (m.b.y - cy) / focal;
        double row[9] = {x2 * x1, x2 * y1, x2, y2 * x1, y2 * y1, y2, x1, y1, 1.0};
        for (int i = 0; i < 9; ++i) for (int j = 0; j < 9; ++j) AtA[i * 9 + j] += row[i] * row[j];
    }
    double evals[9], evecs[81];
    jacobi_eigen(AtA, 9, evals, evecs);
    int km = 0; double best = evals[0];
    for (int i = 1; i < 9; ++i) if (evals[i] < best) { best = evals[i]; km = i; }
    double nrm = 0;
    for (int i = 0; i < 9; ++i) { E[i] = evecs[i * 9 + km]; nrm += E[i] * E[i]; }
    if (nrm < 1e-12) return false;
    nrm = std::sqrt(nrm);
    for (int i = 0; i < 9; ++i) E[i] /= nrm;
    return true;
}

float epipolar_err_px(const PtMatch& m, const double E[9], float focal) {
    const float cx = kWorkW * 0.5f, cy = kWorkH * 0.5f;
    double x1 = (m.a.x - cx) / focal, y1 = (m.a.y - cy) / focal;
    double x2 = (m.b.x - cx) / focal, y2 = (m.b.y - cy) / focal;
    double Ex1[3] = {E[0] * x1 + E[1] * y1 + E[2], E[3] * x1 + E[4] * y1 + E[5], E[6] * x1 + E[7] * y1 + E[8]};
    double Etx2[3] = {E[0] * x2 + E[3] * y2 + E[6], E[1] * x2 + E[4] * y2 + E[7], E[2] * x2 + E[5] * y2 + E[8]};
    double num = std::fabs(x2 * Ex1[0] + y2 * Ex1[1] + Ex1[2]);
    double den = std::sqrt(Ex1[0] * Ex1[0] + Ex1[1] * Ex1[1] + Etx2[0] * Etx2[0] + Etx2[1] * Etx2[1]);
    return static_cast<float>(num / std::max(1e-9, den) * focal);
}

// Pyramidal Lucas-Kanade (2 levels: full + half resolution), 9x9 window.
bool lk_track_level(const uint8_t* prev, const uint8_t* cur, int W, int H, float px, float py, float& ox, float& oy, float& err) {
    float gx = ox, gy = oy;
    for (int it = 0; it < 14; ++it) {
        const int ix = static_cast<int>(std::round(px + gx));
        const int iy = static_cast<int>(std::round(py + gy));
        if (ix < 5 || iy < 5 || ix >= W - 5 || iy >= H - 5) return false;
        double A00 = 0, A01 = 0, A11 = 0, b0 = 0, b1 = 0, e2 = 0;
        for (int dy = -4; dy <= 4; ++dy) {
            for (int dx = -4; dx <= 4; ++dx) {
                int X = ix + dx, Y = iy + dy;
                float I1 = static_cast<float>(cur[Y * W + X]);
                float I0 = static_cast<float>(prev[(Y - static_cast<int>(std::round(gy))) * W + (X - static_cast<int>(std::round(gx)))]);
                // Gradients on current frame (central differences)
                float ddx = 0.5f * (static_cast<float>(cur[Y * W + X + 1]) - static_cast<float>(cur[Y * W + X - 1]));
                float ddy = 0.5f * (static_cast<float>(cur[(Y + 1) * W + X]) - static_cast<float>(cur[(Y - 1) * W + X]));
                float It = I1 - I0;
                A00 += ddx * ddx; A01 += ddx * ddy; A11 += ddy * ddy;
                b0 += ddx * It; b1 += ddy * It;
                e2 += It * It;
            }
        }
        double det = A00 * A11 - A01 * A01;
        if (std::fabs(det) < 1e-3) return false;
        float du = static_cast<float>(-(A11 * b0 - A01 * b1) / det);
        float dv = static_cast<float>(-(-A01 * b0 + A00 * b1) / det);
        gx += du; gy += dv;
        err = static_cast<float>(std::sqrt(e2 / 81.0));
        if (std::fabs(du) < 0.02f && std::fabs(dv) < 0.02f) break;
    }
    ox = gx; oy = gy;
    return true;
}

void downscale_half(const uint8_t* src, uint8_t* dst) {
    for (int y = 0; y < kWorkH / 2; ++y) {
        for (int x = 0; x < kWorkW / 2; ++x) {
            const uint8_t* p = src + (y * 2) * kWorkW + x * 2;
            dst[y * (kWorkW / 2) + x] = static_cast<uint8_t>((p[0] + p[1] + p[kWorkW] + p[kWorkW + 1]) >> 2);
        }
    }
}

int track_klt(const uint8_t* prev, const uint8_t* cur, const std::vector<Pt2>& seeds, std::vector<TrackPt>& out) {
    out.clear();
    std::vector<uint8_t> prevH(static_cast<size_t>(kWorkW / 2 * kWorkH / 2)), curH(prevH.size());
    downscale_half(prev, prevH.data());
    downscale_half(cur, curH.data());
    for (const Pt2& s : seeds) {
        float ox = 0.f, oy = 0.f, err = 1e9f;
        // Coarse level first (half res), then refine at full res.
        float hx = s.x * 0.5f, hy = s.y * 0.5f, herr = 1e9f;
        float hox = 0.f, hoy = 0.f;
        if (lk_track_level(prevH.data(), curH.data(), kWorkW / 2, kWorkH / 2, hx, hy, hox, hoy, herr)) { ox = hox * 2.f; oy = hoy * 2.f; }
        if (!lk_track_level(prev, cur, kWorkW, kWorkH, s.x, s.y, ox, oy, err)) continue;
        TrackPt t; t.prev = s; t.cur = Pt2{s.x + ox, s.y + oy}; t.err = err; t.ok = err < 12.f;
        if (t.ok) out.push_back(t);
        if (static_cast<int>(out.size()) >= 220) break;
    }
    return static_cast<int>(out.size());
}

// Homography (DLT) + RANSAC over KLT correspondences.
bool homography_dlt(const std::vector<TrackPt>& tr, const std::vector<int>& idx, double H[9]) {
    if (idx.size() < 4) return false;
    double A[72][9];
    int rows = 0;
    for (int id : idx) {
        const TrackPt& t = tr[static_cast<size_t>(id)];
        double x = t.prev.x, y = t.prev.y, u = t.cur.x, v = t.cur.y;
        double r1[9] = {-x, -y, -1, 0, 0, 0, u * x, u * y, u};
        double r2[9] = {0, 0, 0, -x, -y, -1, v * x, v * y, v};
        for (int k = 0; k < 9; ++k) { A[rows][k] = r1[k]; }
        rows++;
        for (int k = 0; k < 9; ++k) { A[rows][k] = r2[k]; }
        rows++;
        if (rows >= 72) break;
    }
    // Solve smallest singular vector via AtA Jacobi (9x9).
    double AtA[81] = {0};
    for (int r = 0; r < rows; ++r) for (int i = 0; i < 9; ++i) for (int j = 0; j < 9; ++j) AtA[i * 9 + j] += A[r][i] * A[r][j];
    double evals[9], evecs[81];
    jacobi_eigen(AtA, 9, evals, evecs);
    int km = 0; double best = evals[0];
    for (int i = 1; i < 9; ++i) if (evals[i] < best) { best = evals[i]; km = i; }
    double nrm = 0;
    for (int i = 0; i < 9; ++i) { H[i] = evecs[i * 9 + km]; nrm += H[i] * H[i]; }
    if (nrm < 1e-12 || std::fabs(H[8]) < 1e-9) return false;
    for (int i = 0; i < 9; ++i) H[i] /= H[8];
    return true;
}

float homography_err(const TrackPt& t, const double H[9]) {
    double x = t.prev.x, y = t.prev.y;
    double w = H[6] * x + H[7] * y + H[8];
    if (std::fabs(w) < 1e-9) return 1e9f;
    double u = (H[0] * x + H[1] * y + H[2]) / w;
    double v = (H[3] * x + H[4] * y + H[5]) / w;
    return static_cast<float>(std::sqrt((u - t.cur.x) * (u - t.cur.x) + (v - t.cur.y) * (v - t.cur.y)));
}

// Triangulate by closest point between ray1 (origin, d1) and ray2 (t, R*d2). Relative scale (|t|=1).
struct Pt3 { float x = 0, y = 0, z = 0; };
bool triangulate(const Pt2& p1, const Pt2& p2, const float R[9], const float tdir[3], float focal, Pt3& out, float& depth) {
    const float cx = kWorkW * 0.5f, cy = kWorkH * 0.5f;
    float d1[3] = {(p1.x - cx) / focal, (p1.y - cy) / focal, 1.f};
    float d2n[3] = {(p2.x - cx) / focal, (p2.y - cy) / focal, 1.f};
    float d2[3] = {R[0] * d2n[0] + R[1] * d2n[1] + R[2] * d2n[2], R[3] * d2n[0] + R[4] * d2n[1] + R[5] * d2n[2], R[6] * d2n[0] + R[7] * d2n[1] + R[8] * d2n[2]};
    float n1 = std::sqrt(d1[0] * d1[0] + d1[1] * d1[1] + d1[2] * d1[2]);
    float n2 = std::sqrt(d2[0] * d2[0] + d2[1] * d2[1] + d2[2] * d2[2]);
    if (n1 < 1e-9 || n2 < 1e-9) return false;
    for (int i = 0; i < 3; ++i) { d1[i] /= n1; d2[i] /= n2; }
    // Solve closest points between lines P=a*d1, Q=t + b*d2.
    double a11 = 1.0, a12 = -(d1[0] * d2[0] + d1[1] * d2[1] + d1[2] * d2[2]), a22 = 1.0;
    double det = a11 * a22 - a12 * a12;
    if (std::fabs(det) < 1e-6) return false;
    double w0x = -tdir[0], w0y = -tdir[1], w0z = -tdir[2];
    double b1 = d1[0] * w0x + d1[1] * w0y + d1[2] * w0z;
    double b2 = -(d2[0] * w0x + d2[1] * w0y + d2[2] * w0z);
    double a = (a22 * b1 - a12 * b2) / det;
    double b = (a11 * b2 - a12 * b1) / det;
    if (a <= 0.05 || b <= 0.05) return false;
    float px = static_cast<float>(a * d1[0]), py = static_cast<float>(a * d1[1]), pz = static_cast<float>(a * d1[2]);
    float qx = static_cast<float>(tdir[0] + b * d2[0]), qy = static_cast<float>(tdir[1] + b * d2[1]), qz = static_cast<float>(tdir[2] + b * d2[2]);
    out = Pt3{(px + qx) * 0.5f, (py + qy) * 0.5f, (pz + qz) * 0.5f};
    depth = static_cast<float>(a);
    return depth < 500.f;
}

void quat_to_matrix(float qw, float qx, float qy, float qz, float R[9]) {
    float n = std::sqrt(qw*qw + qx*qx + qy*qy + qz*qz); if (n < 1e-9) { qw=1;qx=qy=qz=0; n=1; }
    qw/=n; qx/=n; qy/=n; qz/=n;
    R[0]=1-2*(qy*qy+qz*qz); R[1]=2*(qx*qy-qz*qw); R[2]=2*(qx*qz+qy*qw);
    R[3]=2*(qx*qy+qz*qw); R[4]=1-2*(qx*qx+qz*qz); R[5]=2*(qy*qz-qx*qw);
    R[6]=2*(qx*qz-qy*qw); R[7]=2*(qy*qz+qx*qw); R[8]=1-2*(qx*qx+qy*qy);
}

// Floor RANSAC over triangulated points (camera space, y down). Prefers planes with normal ~ -y (up).
bool floor_ransac(const std::vector<Pt3>& pts, PvFloorPlane& out) {
    if (pts.size() < 12) return false;
    uint32_t s = 1234567u;
    auto rnd = [&]() { s = s * 1664525u + 1013904223u; return s >> 8; };
    float best_n[3] = {0,-1,0}; float best_d = 1e9f; int best_in = 0;
    std::vector<int> inliers;
    for (int iter = 0; iter < 90; ++iter) {
        int i0 = static_cast<int>(rnd() % pts.size()), i1 = static_cast<int>(rnd() % pts.size()), i2 = static_cast<int>(rnd() % pts.size());
        if (i0 == i1 || i1 == i2 || i0 == i2) continue;
        const Pt3& A = pts[static_cast<size_t>(i0)]; const Pt3& B = pts[static_cast<size_t>(i1)]; const Pt3& C = pts[static_cast<size_t>(i2)];
        float u[3] = {B.x-A.x, B.y-A.y, B.z-A.z}, v[3] = {C.x-A.x, C.y-A.y, C.z-A.z};
        float n[3] = {u[1]*v[2]-u[2]*v[1], u[2]*v[0]-u[0]*v[2], u[0]*v[1]-u[1]*v[0]};
        float ln = std::sqrt(n[0]*n[0]+n[1]*n[1]+n[2]*n[2]);
        if (ln < 1e-9) continue;
        n[0]/=ln; n[1]/=ln; n[2]/=ln;
        if (n[1] > 0) { n[0]=-n[0]; n[1]=-n[1]; n[2]=-n[2]; } // normal up => y negative in cam-down space
        if (n[1] > -0.45f) continue; // must be floor-like
        float d = n[0]*A.x + n[1]*A.y + n[2]*A.z;
        if (d >= 0) continue;
        int cnt = 0;
        for (const Pt3& P : pts) if (std::fabs(n[0]*P.x + n[1]*P.y + n[2]*P.z - d) < 0.06f + 0.02f*std::fabs(P.z)) cnt++;
        if (cnt > best_in) { best_in = cnt; best_n[0]=n[0]; best_n[1]=n[1]; best_n[2]=n[2]; best_d = d; }
    }
    if (best_in < 10 || best_d > -1e-6f) return false;
    // Scale: camera height above floor ~1.55m; plane offset along its normal in relative units.
    float scale = 1.55f / std::max(1e-6f, -best_d);
    out.nx = best_n[0]; out.ny = best_n[1]; out.nz = best_n[2];
    out.dist_m = -best_d * scale;
    out.inliers = best_in;
    out.inlier_ratio = static_cast<float>(best_in) / static_cast<float>(pts.size());
    out.confidence = static_cast<float>(std::min(0.9, out.inlier_ratio * 1.6));
    return true;
}

// NCC template search for the world anchor (patch captured at image center).
float anchor_ncc_search(const uint8_t* img_raw, const uint8_t* patch_raw, int pw, int ph, int cx, int cy, float& odx, float& ody) {
    // 3x3 box-smoothed copies reduce downscale aliasing before NCC (Idea 10 robustness).
    static thread_local std::vector<uint8_t> sm_img;
    static thread_local std::vector<uint8_t> sm_patch;
    sm_img.assign(static_cast<size_t>(kWorkW * kWorkH), 0);
    sm_patch.assign(static_cast<size_t>(pw * ph), 0);
    auto blur_at = [](const uint8_t* src, int W, int x, int y) {
        int s = 0;
        for (int dy = -1; dy <= 1; ++dy) for (int dx = -1; dx <= 1; ++dx) s += src[(y + dy) * W + (x + dx)];
        return static_cast<uint8_t>(s / 9);
    };
    for (int y = 1; y < kWorkH - 1; ++y) for (int x = 1; x < kWorkW - 1; ++x) sm_img[static_cast<size_t>(y * kWorkW + x)] = blur_at(img_raw, kWorkW, x, y);
    for (int y = 1; y < ph - 1; ++y) for (int x = 1; x < pw - 1; ++x) sm_patch[static_cast<size_t>(y * pw + x)] = blur_at(patch_raw, pw, x, y);
    // Second blur pass (~5x5 effective) for fractional-shift robustness.
    {
        static thread_local std::vector<uint8_t> tmp_img, tmp_patch;
        tmp_img = sm_img; tmp_patch = sm_patch;
        for (int y = 1; y < kWorkH - 1; ++y) for (int x = 1; x < kWorkW - 1; ++x) sm_img[static_cast<size_t>(y * kWorkW + x)] = blur_at(tmp_img.data(), kWorkW, x, y);
        for (int y = 1; y < ph - 1; ++y) for (int x = 1; x < pw - 1; ++x) sm_patch[static_cast<size_t>(y * pw + x)] = blur_at(tmp_patch.data(), pw, x, y);
    }
    const uint8_t* img = sm_img.data();
    const uint8_t* patch = sm_patch.data();
    float best = -2.f; int bx = cx, by = cy;
    // Patch statistics
    double pmean = 0; for (int i = 0; i < pw * ph; ++i) pmean += patch[i]; pmean /= (pw * ph);
    double pvar = 0; for (int i = 0; i < pw * ph; ++i) { double d = patch[i] - pmean; pvar += d * d; }
    if (pvar < 1e-6) return -2.f;
    const int R = 22;
    for (int oy = -R; oy <= R; oy += 2) {
        for (int ox = -R; ox <= R; ox += 2) {
            int x0 = cx - pw / 2 + ox, y0 = cy - ph / 2 + oy;
            if (x0 < 1 || y0 < 1 || x0 + pw >= kWorkW - 1 || y0 + ph >= kWorkH - 1) continue;
            double im = 0, iv = 0, cov = 0;
            for (int y = 0; y < ph; ++y) {
                const uint8_t* row = img + (y0 + y) * kWorkW + x0;
                const uint8_t* prow = patch + y * pw;
                for (int x = 0; x < pw; ++x) { double dv = row[x]; double pv = prow[x]; im += dv; }
            }
            im /= (pw * ph);
            for (int y = 0; y < ph; ++y) {
                const uint8_t* row = img + (y0 + y) * kWorkW + x0;
                const uint8_t* prow = patch + y * pw;
                for (int x = 0; x < pw; ++x) { double dv = row[x] - im; double pv = prow[x] - pmean; cov += dv * pv; iv += dv * dv; }
            }
            if (iv < 1e-6) continue;
            float v = static_cast<float>(cov / std::sqrt(iv * pvar));
            if (v > best) { best = v; bx = cx + ox; by = cy + oy; }
        }
    }
    odx = static_cast<float>(bx - cx); ody = static_cast<float>(by - cy);
    return best;
}

// Skin-tone vote in YUV (Cb/Cr ranges) over a normalized box region.
float skin_ratio_yuv(const uint8_t* y_ptr, const uint8_t* u_ptr, const uint8_t* v_ptr,
                     int32_t w, int32_t h, int32_t y_stride, int32_t uv_stride, int32_t uv_px,
                     float bx, float by, float bw, float bh) {
    if (!u_ptr || !v_ptr || uv_stride <= 0 || uv_px <= 0) return 0.f;
    int x0 = std::max(0, static_cast<int>((bx - bw * 0.3f) * w));
    int x1 = std::min(w - 1, static_cast<int>((bx + bw * 0.3f) * w));
    int y0 = std::max(0, static_cast<int>((by - bh * 0.45f) * h));
    int y1 = std::min(h - 1, static_cast<int>((by + bh * 0.1f) * h));
    if (x1 <= x0 || y1 <= y0) return 0.f;
    int skin = 0, tot = 0;
    int stepx = std::max(1, (x1 - x0) / 12), stepy = std::max(1, (y1 - y0) / 12);
    for (int py = y0; py <= y1; py += stepy) {
        for (int px = x0; px <= x1; px += stepx) {
            float Y = y_ptr[py * y_stride + px];
            int off = (py / 2) * uv_stride + (px / 2) * uv_px;
            float Cb = u_ptr[off], Cr = v_ptr[off];
            tot++;
            // Classic YCbCr skin locus (rough, lighting tolerant).
            if (Y > 40.f && Y < 235.f && Cb > 82.f && Cb < 140.f && Cr > 130.f && Cr < 185.f && Cr > Cb + 8.f) skin++;
        }
    }
    return tot > 0 ? static_cast<float>(skin) / tot : 0.f;
}

// Per-frame VIO extras (Ideas 2/3/4/6/9/10) + IMU fusion (Idea 7).
static bool update_vio_extras(const uint8_t* cur, const uint8_t* u_ptr, const uint8_t* v_ptr,
                              int32_t src_w, int32_t src_h, int32_t uv_stride, int32_t uv_px,
                              float focal_px, float avg_luma) {
    if (!cur) return false;
    float focal = (focal_px > 1.f) ? focal_px * (static_cast<float>(kWorkW) / std::max(1, src_w)) : 280.f;
    focal = std::max(80.f, std::min(600.f, focal));

    std::vector<OrbFeat> cur_feats;
    fast_corners(cur, 0, kWorkH / 2, cur_feats, 22.f);
    fast_corners(cur, kWorkH / 2, kWorkH, cur_feats, 22.f);
    const size_t kMaxF = 260;
    if (cur_feats.size() > kMaxF) {
        std::nth_element(cur_feats.begin(), cur_feats.begin() + static_cast<long>(kMaxF), cur_feats.end(),
                         [](const OrbFeat& a, const OrbFeat& b) { return a.score > b.score; });
        cur_feats.resize(kMaxF);
    }
    for (auto& f : cur_feats) compute_brief(cur, static_cast<int>(f.p.x), static_cast<int>(f.p.y), f.desc);

    float Rdelta[9] = {1,0,0, 0,1,0, 0,0,1};
    float qcur[4] = {1,0,0,0};
    {
        std::lock_guard<std::mutex> lk(g_state.imu_state_mtx);
        for (int i = 0; i < 4; ++i) qcur[i] = g_state.fused_q[i];
    }
    if (g_state.vio_prev_q_valid) {
        float Rcur[9], Rprev[9];
        quat_to_matrix(qcur[0], qcur[1], qcur[2], qcur[3], Rcur);
        quat_to_matrix(g_state.vio_prev_q[0], g_state.vio_prev_q[1], g_state.vio_prev_q[2], g_state.vio_prev_q[3], Rprev);
        for (int r = 0; r < 3; ++r) for (int c = 0; c < 3; ++c) {
            double v = 0; for (int k = 0; k < 3; ++k) v += Rcur[r*3+k] * Rprev[c*3+k];
            Rdelta[r*3+c] = static_cast<float>(v);
        }
    }
    for (int i = 0; i < 4; ++i) g_state.vio_prev_q[i] = qcur[i];
    g_state.vio_prev_q_valid = true;

    std::vector<Pt3> tri_pts;
    if (!g_state.prev_feats.empty() && !cur_feats.empty() &&
        g_state.prev_vio_gray.size() == static_cast<size_t>(kWorkW * kWorkH)) {
        // Mutual-NN descriptor matching
        std::vector<PtMatch> matches;
        {
            auto& A = g_state.prev_feats;
            std::vector<int> bestB(A.size(), -1), bestA(cur_feats.size(), -1), bestBd(A.size(), 1000000), bestAd(cur_feats.size(), 1000000);
            for (size_t i = 0; i < A.size(); ++i) {
                for (size_t j = 0; j < cur_feats.size(); ++j) {
                    int d = hamming256(A[i].desc, cur_feats[j].desc);
                    if (d < bestBd[i]) { bestBd[i] = d; bestB[i] = static_cast<int>(j); }
                    if (d < bestAd[j]) { bestAd[j] = d; bestA[j] = static_cast<int>(i); }
                }
            }
            for (size_t i = 0; i < A.size(); ++i) {
                int j = bestB[i];
                if (j >= 0 && bestA[static_cast<size_t>(j)] == static_cast<int>(i) && bestBd[i] <= 72) {
                    PtMatch m; m.a = Pt2{A[i].p.x, A[i].p.y}; m.b = cur_feats[static_cast<size_t>(j)].p; m.dist = bestBd[i];
                    matches.push_back(m);
                }
            }
        }
        g_state.depth.matched_orb = static_cast<int32_t>(matches.size());

        // Essential-matrix RANSAC (normalized 8-point)
        if (matches.size() >= 12) {
            uint32_t rs = 0x1234ABCDu;
            auto rnd = [&]() { rs = rs * 1664525u + 1013904223u; return rs >> 8; };
            double Ebest[9] = {0}; int best_in = 0;
            for (int it = 0; it < 48; ++it) {
                std::vector<int> sample;
                while (sample.size() < 8) { int v = static_cast<int>(rnd() % matches.size()); if (std::find(sample.begin(), sample.end(), v) == sample.end()) sample.push_back(v); }
                double E[9];
                if (!essential_8pt(matches, sample, focal, E)) continue;
                int cnt = 0;
                for (auto& m : matches) if (epipolar_err_px(m, E, focal) < 1.6f) cnt++;
                if (cnt > best_in) { best_in = cnt; for (int k = 0; k < 9; ++k) Ebest[k] = E[k]; }
            }
            if (best_in >= 10) {
                float rn[3] = {0,0,0};
                for (int r = 0; r < 3; ++r) for (int c = 0; c < 3; ++c) rn[r] += static_cast<float>(Ebest[r*3+c] * Ebest[r*3+c]);
                int r0 = 0, r1 = 1;
                if (rn[1] > rn[0]) { r0 = 1; r1 = 0; }
                if (rn[2] > rn[r0]) { r1 = r0; r0 = 2; } else if (rn[2] > rn[r1]) r1 = 2;
                double a[3] = {Ebest[r0*3], Ebest[r0*3+1], Ebest[r0*3+2]};
                double b[3] = {Ebest[r1*3], Ebest[r1*3+1], Ebest[r1*3+2]};
                float tdir[3] = {static_cast<float>(a[1]*b[2]-a[2]*b[1]), static_cast<float>(a[2]*b[0]-a[0]*b[2]), static_cast<float>(a[0]*b[1]-a[1]*b[0])};
                float tn = std::sqrt(tdir[0]*tdir[0] + tdir[1]*tdir[1] + tdir[2]*tdir[2]);
                if (tn > 1e-9f) {
                    for (float& v : tdir) v /= tn;
                    std::vector<int> inl;
                    for (size_t i = 0; i < matches.size(); ++i) if (epipolar_err_px(matches[i], Ebest, focal) < 1.6f) inl.push_back(static_cast<int>(i));
                    int pos = 0, neg = 0;
                    for (int id : inl) {
                        Pt3 P; float dep;
                        float tt[3] = {tdir[0], tdir[1], tdir[2]};
                        if (triangulate(matches[static_cast<size_t>(id)].a, matches[static_cast<size_t>(id)].b, Rdelta, tt, focal, P, dep)) pos++;
                        float t2[3] = {-tdir[0], -tdir[1], -tdir[2]};
                        if (triangulate(matches[static_cast<size_t>(id)].a, matches[static_cast<size_t>(id)].b, Rdelta, t2, focal, P, dep)) neg++;
                    }
                    if (neg > pos) for (float& v : tdir) v = -v;
                    for (int id : inl) {
                        Pt3 P; float dep;
                        if (triangulate(matches[static_cast<size_t>(id)].a, matches[static_cast<size_t>(id)].b, Rdelta, tdir, focal, P, dep)) tri_pts.push_back(P);
                    }
                }
            }
        }

        // KLT + homography corroboration (Idea 3)
        std::vector<Pt2> seeds;
        for (auto& f : g_state.prev_feats) seeds.push_back(Pt2{f.p.x, f.p.y});
        std::vector<TrackPt> tracked;
        track_klt(g_state.prev_vio_gray.data(), cur, seeds, tracked);
        g_state.depth.tracked_points = static_cast<int32_t>(tracked.size());
        if (!tracked.empty()) {
            std::vector<float> errs; errs.reserve(tracked.size());
            for (auto& t : tracked) errs.push_back(t.err);
            std::nth_element(errs.begin(), errs.begin() + errs.size() / 2, errs.end());
            g_state.depth.reproj_err_px = errs[errs.size() / 2];
        }
        if (tracked.size() >= 12) {
            uint32_t rs = 0x77AA55u;
            auto rnd = [&]() { rs = rs * 1664525u + 1013904223u; return rs >> 8; };
            int best_h = 0;
            for (int it = 0; it < 48; ++it) {
                std::vector<int> sample;
                while (sample.size() < 6) { int v = static_cast<int>(rnd() % tracked.size()); if (std::find(sample.begin(), sample.end(), v) == sample.end()) sample.push_back(v); }
                double H[9];
                if (!homography_dlt(tracked, sample, H)) continue;
                int cnt = 0;
                for (auto& t : tracked) if (homography_err(t, H) < 2.0f) cnt++;
                if (cnt > best_h) best_h = cnt;
            }
            (void)best_h;
        }
    }

    // Depth + floor (Ideas 4/6). Triangulated points are relative-scale; floor fit
    // is expressed metrically by assuming a 1.55 m camera height above the floor.
    if (tri_pts.size() >= 12) {
        PvFloorPlane fl{};
        if (floor_ransac(tri_pts, fl)) {
            g_state.floor = fl;
            std::vector<float> deps; deps.reserve(tri_pts.size());
            for (auto& P : tri_pts) deps.push_back(std::sqrt(P.x*P.x + P.y*P.y + P.z*P.z));
            std::nth_element(deps.begin(), deps.begin() + deps.size() / 2, deps.end());
            float med = deps[deps.size() / 2];
            float mscale = (med > 1e-6f) ? (4.0f / med) : 1.f;
            g_state.depth.median_depth_m = med * mscale;
            float best_c = 1e18f, cdep = 0.f;
            for (auto& P : tri_pts) {
                float dc = std::fabs(P.x) + std::fabs(P.y);
                if (dc < best_c) { best_c = dc; cdep = std::sqrt(P.x*P.x + P.y*P.y + P.z*P.z) * mscale; }
            }
            g_state.depth.center_depth_m = cdep;
        } else {
            g_state.floor.confidence *= 0.9f;
        }
    }

    // Lighting histogram (Idea 9)
    {
        const int x0 = kWorkW / 4, x1 = 3 * kWorkW / 4, y0 = kWorkH / 4, y1 = 3 * kWorkH / 4;
        int hist[32] = {0}; int tot = 0;
        for (int y = y0; y < y1; y += 2) for (int x = x0; x < x1; x += 2) { hist[cur[y * kWorkW + x] >> 3]++; tot++; }
        if (tot > 0) {
            auto pct = [&](float q) {
                int need = static_cast<int>(q * tot), acc = 0;
                for (int b = 0; b < 32; ++b) { acc += hist[b]; if (acc >= need) return b * 8.f + 4.f; }
                return 255.f;
            };
            PvLighting L{};
            L.avg_luma = avg_luma;
            L.p10 = pct(0.10f); L.p50 = pct(0.50f); L.p90 = pct(0.90f);
            L.gain = std::max(0.5f, std::min(2.2f, 120.f / std::max(1.f, L.p50)));
            float warm_k = 5000.f;
            if (u_ptr && v_ptr && uv_stride > 0 && uv_px > 0 && src_w > 0 && src_h > 0) {
                double su = 0, sv = 0; int cn = 0;
                for (int py = src_h / 2 - 8; py < src_h / 2 + 8; py += 4)
                    for (int px = src_w / 2 - 8; px < src_w / 2 + 8; px += 4) {
                        if (px < 0 || py < 0 || px >= src_w || py >= src_h) continue;
                        int off = (py / 2) * uv_stride + (px / 2) * uv_px;
                        su += u_ptr[off]; sv += v_ptr[off]; cn++;
                    }
                if (cn > 0) {
                    double duv = (sv / cn) - (su / cn);
                    warm_k = static_cast<float>(std::max(2700.0, std::min(7500.0, 5000.0 - duv * 45.0)));
                }
            }
            L.temperature_k = warm_k;
            g_state.lighting = L;
        }
    }

    // Anchor NCC (Idea 10)
    if (g_state.anchor_captured && g_state.anchor_patch.size() == 48u * 48u) {
        float odx = 0, ody = 0;
        float conf = anchor_ncc_search(cur, g_state.anchor_patch.data(), 48, 48, kWorkW / 2, kWorkH / 2, odx, ody);
        PvAnchorStatus as{};
        as.id = g_state.anchor_id;
        as.dx_px = odx + g_state.anchor_drift_x;
        as.dy_px = ody + g_state.anchor_drift_y;
        as.confidence = std::max(0.f, conf);
        as.tracking = conf > 0.65f ? 1 : 0;
        if (as.tracking) {
            g_state.anchor_drift_x += odx * 0.35f;
            g_state.anchor_drift_y += ody * 0.35f;
        }
        g_state.anchor = as;
    }

    g_state.prev_feats.clear();
    for (auto& f : cur_feats) {
        OrbFeatF nf; nf.p.x = f.p.x; nf.p.y = f.p.y; nf.score = f.score;
        for (int k = 0; k < 4; ++k) nf.desc[k] = f.desc[k];
        g_state.prev_feats.push_back(nf);
    }
    g_state.prev_vio_gray.assign(cur, cur + static_cast<size_t>(kWorkW * kWorkH));
    return true;
}

static void imu_fusion_update(float gx, float gy, float gz, float ax, float ay, float az,
                              float mx, float my, float mz, bool has_mag, int64_t ts_ns) {
    std::lock_guard<std::mutex> lk(g_state.imu_state_mtx);
    float dt = 0.01f;
    if (g_state.last_imu_raw_ns > 0 && ts_ns > g_state.last_imu_raw_ns)
        dt = std::max(0.001f, std::min(0.1f, static_cast<float>(ts_ns - g_state.last_imu_raw_ns) * 1e-9f));
    g_state.last_imu_raw_ns = ts_ns;
    if (std::fabs(ax) + std::fabs(ay) + std::fabs(az) > 0.1f) {
        g_state.last_accel[0] = ax; g_state.last_accel[1] = ay; g_state.last_accel[2] = az;
    }
    if (has_mag) { g_state.last_mag[0] = mx; g_state.last_mag[1] = my; g_state.last_mag[2] = mz; g_state.has_mag = true; }
    const float rad2deg = 57.29578f;
    // Portrait axes: gx -> pitch rate, gy -> roll rate, gz -> yaw rate.
    g_state.fus_pitch += gx * rad2deg * dt;
    g_state.fus_roll += gy * rad2deg * dt;
    g_state.fus_yaw += -gz * rad2deg * dt;
    float anx = g_state.last_accel[0], any_ = g_state.last_accel[1], anz = g_state.last_accel[2];
    float amag = std::sqrt(anx*anx + any_*any_ + anz*anz);
    if (amag > 4.f && amag < 16.f) {
        float acc_pitch = std::atan2(-anx, std::sqrt(any_*any_ + anz*anz)) * rad2deg;
        float acc_roll = std::atan2(any_, anz) * rad2deg;
        const float ka = 0.025f;
        g_state.fus_pitch += (acc_pitch - g_state.fus_pitch) * ka;
        g_state.fus_roll += (acc_roll - g_state.fus_roll) * ka;
    }
    if (g_state.has_mag) {
        float mmx = g_state.last_mag[0], mmy = g_state.last_mag[1], mmz = g_state.last_mag[2];
        float ph = g_state.fus_pitch / rad2deg, rl = g_state.fus_roll / rad2deg;
        float xh = mmx * std::cos(ph) + mmz * std::sin(ph);
        float yh = mmx * std::sin(rl) * std::sin(ph) + mmy * std::cos(rl) - mmz * std::sin(rl) * std::cos(ph);
        if (std::fabs(xh) + std::fabs(yh) > 1.f) {
            float heading = std::atan2(yh, xh) * rad2deg;
            float diff = heading - g_state.fus_yaw;
            while (diff > 180.f) diff -= 360.f;
            while (diff < -180.f) diff += 360.f;
            g_state.fus_yaw += diff * 0.012f;
        }
    }
    while (g_state.fus_yaw > 180.f) g_state.fus_yaw -= 360.f;
    while (g_state.fus_yaw < -180.f) g_state.fus_yaw += 360.f;
    float hy = g_state.fus_yaw * 0.5f / rad2deg, hp = g_state.fus_pitch * 0.5f / rad2deg, hr = g_state.fus_roll * 0.5f / rad2deg;
    float cy = std::cos(hy), sy = std::sin(hy), cp = std::cos(hp), sp = std::sin(hp), cr = std::cos(hr), sr = std::sin(hr);
    g_state.fused_q[0] = cy*cp*cr + sy*sp*sr;
    g_state.fused_q[1] = cy*cp*sr - sy*sp*cr;
    g_state.fused_q[2] = cy*sp*cr + sy*cp*sr;
    g_state.fused_q[3] = sy*cp*cr - cy*sp*sr;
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
    g_state.bg_model.clear();
    g_state.prev_vio_gray.clear();
    g_state.prev_feats.clear();
    g_state.floor = PvFloorPlane{}; g_state.depth = PvDepthStats{}; g_state.lighting = PvLighting{};
    g_state.vio_prev_q_valid = false;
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
    // Global motion compensation (Idea 3): integer shift minimizing SAD on a coarse grid,
    // so a panning camera does not flood the motion mask.
    int gshift_x = 0, gshift_y = 0;
    {
        long best_sad = -1;
        const uint8_t* cur = g_state.cur_gray.data();
        const uint8_t* prv = g_state.prev_gray.data();
        for (int dy = -3; dy <= 3; ++dy) {
            for (int dx = -3; dx <= 3; ++dx) {
                long sad = 0;
                for (int y = 32; y < kWorkH - 32; y += 16) {
                    for (int x = 32; x < kWorkW - 32; x += 16) {
                        int px = std::max(0, std::min(kWorkW - 1, x + dx));
                        int py = std::max(0, std::min(kWorkH - 1, y + dy));
                        sad += std::abs(static_cast<int>(cur[y * kWorkW + x]) - static_cast<int>(prv[py * kWorkW + px]));
                    }
                }
                if (best_sad < 0 || sad < best_sad) { best_sad = sad; gshift_x = dx; gshift_y = dy; }
            }
        }
    }
    if (gshift_x != 0 || gshift_y != 0) {
        std::vector<uint8_t> shifted(static_cast<size_t>(kWorkW * kWorkH));
        const uint8_t* prv = g_state.prev_gray.data();
        for (int y = 0; y < kWorkH; ++y) {
            int sy = std::max(0, std::min(kWorkH - 1, y + gshift_y));
            for (int x = 0; x < kWorkW; ++x) {
                int sx = std::max(0, std::min(kWorkW - 1, x + gshift_x));
                shifted[static_cast<size_t>(y * kWorkW + x)] = prv[sy * kWorkW + sx];
            }
        }
        compute_frame_diff(g_state.cur_gray.data(), shifted.data(), g_state.diff_mask.data(), kWorkW * kWorkH, 22);
    } else {
        compute_frame_diff(g_state.cur_gray.data(), g_state.prev_gray.data(), g_state.diff_mask.data(), kWorkW * kWorkH, 22);
    }
    if (g_state.bg_model.size() != static_cast<size_t>(kWorkW * kWorkH)) g_state.bg_model.assign(static_cast<size_t>(kWorkW * kWorkH), 0.f);
    if (gshift_x != 0 || gshift_y != 0) {
        std::vector<float> shifted(static_cast<size_t>(kWorkW * kWorkH));
        for (int y = 0; y < kWorkH; ++y) {
            int sy = std::max(0, std::min(kWorkH - 1, y + gshift_y));
            for (int x = 0; x < kWorkW; ++x) {
                int sx = std::max(0, std::min(kWorkW - 1, x + gshift_x));
                shifted[static_cast<size_t>(y * kWorkW + x)] = g_state.bg_model[static_cast<size_t>(sy * kWorkW + sx)];
            }
        }
        g_state.bg_model.swap(shifted);
    }
    if (g_state.frames_processed.load(std::memory_order_relaxed) == 0) {
        for (int i = 0; i < kWorkW * kWorkH; ++i) g_state.bg_model[static_cast<size_t>(i)] = static_cast<float>(g_state.cur_gray[static_cast<size_t>(i)]);
    } else {
        for (int i = 0; i < kWorkW * kWorkH; ++i) {
            float bg = g_state.bg_model[static_cast<size_t>(i)];
            float cur = static_cast<float>(g_state.cur_gray[static_cast<size_t>(i)]);
            if (std::fabs(cur - bg) > 18.f) g_state.diff_mask[static_cast<size_t>(i)] = 255;
            else g_state.bg_model[static_cast<size_t>(i)] = bg + (cur - bg) * 0.03f;
        }
    }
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
            float conf = d.confidence;
            {
                float skin = skin_ratio_yuv(y_ptr, u_ptr, v_ptr, meta->width, meta->height, meta->row_stride, uv_stride, uv_pixel_stride, d.x, d.y, d.w, d.h);
                if (skin > 0.10f) conf = std::min(0.95f, conf + skin * 0.9f);
            }
            g_state.tracks[best].update(d.x, d.y, d.w, d.h, dt, conf, team, meta->timestamp_ns);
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

    if (tier < 2) {
        update_vio_extras(g_state.prev_gray.data(), u_ptr, v_ptr, meta->width, meta->height,
                          uv_stride, uv_pixel_stride, meta->focal_length_px, avg_luma);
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
    snap.floor = g_state.floor;
    snap.depth = g_state.depth;
    snap.lighting = g_state.lighting;
    snap.anchor = g_state.anchor;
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

void pv_submit_imu_raw(float gx, float gy, float gz, float ax, float ay, float az,
                       float mx, float my, float mz, int32_t has_mag, int64_t timestamp_ns) {
    imu_fusion_update(gx, gy, gz, ax, ay, az, mx, my, mz, has_mag != 0, timestamp_ns);
}

PvFusedOrientation pv_get_fused_orientation() {
    PvFusedOrientation o{};
    std::lock_guard<std::mutex> lk(g_state.imu_state_mtx);
    o.yaw_deg = g_state.fus_yaw; o.pitch_deg = g_state.fus_pitch; o.roll_deg = g_state.fus_roll;
    o.qw = g_state.fused_q[0]; o.qx = g_state.fused_q[1]; o.qy = g_state.fused_q[2]; o.qz = g_state.fused_q[3];
    o.timestamp_ns = g_state.last_imu_raw_ns;
    return o;
}

PvFloorPlane pv_get_floor_plane() { return g_state.ring[g_state.publish_index.load(std::memory_order_acquire)].floor; }
PvDepthStats pv_get_depth_stats() { return g_state.ring[g_state.publish_index.load(std::memory_order_acquire)].depth; }
PvLighting pv_get_lighting() { return g_state.ring[g_state.publish_index.load(std::memory_order_acquire)].lighting; }

void pv_anchor_capture(int32_t anchor_id) {
    if (!g_state.initialized.load(std::memory_order_acquire) || g_state.prev_gray.empty()) return;
    const uint8_t* src = g_state.prev_gray.data();
    const int pw = 48, ph = 48;
    g_state.anchor_patch.assign(static_cast<size_t>(pw * ph), 0);
    int x0 = kWorkW / 2 - pw / 2, y0 = kWorkH / 2 - ph / 2;
    for (int y = 0; y < ph; ++y)
        for (int x = 0; x < pw; ++x)
            g_state.anchor_patch[static_cast<size_t>(y * pw + x)] = src[(y0 + y) * kWorkW + (x0 + x)];
    g_state.anchor_id = anchor_id;
    g_state.anchor_captured = true;
    g_state.anchor_drift_x = 0.f; g_state.anchor_drift_y = 0.f;
    PvAnchorStatus as{}; as.id = anchor_id; as.confidence = 1.f; as.tracking = 1;
    g_state.anchor = as;
}

void pv_anchor_reset() {
    g_state.anchor_captured = false;
    g_state.anchor_patch.clear();
    g_state.anchor_drift_x = 0.f; g_state.anchor_drift_y = 0.f;
    g_state.anchor = PvAnchorStatus{};
}

PvAnchorStatus pv_get_anchor_status() { return g_state.ring[g_state.publish_index.load(std::memory_order_acquire)].anchor; }

#if defined(__ANDROID__) && defined(__ANDROID_API__) && __ANDROID_API__ >= 29
void pv_submit_hwbuffer(AHardwareBuffer* buffer, const PvFrameMeta* meta) {
    if (!buffer || !meta) return;
    AHardwareBuffer_Desc desc{};
    AHardwareBuffer_describe(buffer, &desc);
    if (desc.format != AHARDWAREBUFFER_FORMAT_R8) return;
    void* ptr = nullptr;
    if (AHardwareBuffer_lock(buffer, AHARDWAREBUFFER_USAGE_CPU_READ_OFTEN, -1, nullptr, &ptr) != 0 || !ptr) return;
    PvFrameMeta m = *meta;
    m.width = static_cast<int32_t>(desc.width);
    m.height = static_cast<int32_t>(desc.height);
    m.row_stride = static_cast<int32_t>(desc.stride);
    pv_submit_yuv_plane(static_cast<const uint8_t*>(ptr), nullptr, nullptr, 0, 0, &m);
    AHardwareBuffer_unlock(buffer, nullptr);
}
#endif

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

extern "C" JNIEXPORT void JNICALL
Java_com_shootar_phantom_PhantomVisionBridge_nativeSubmitImuRaw(JNIEnv*, jclass,
    jfloat gx, jfloat gy, jfloat gz, jfloat ax, jfloat ay, jfloat az,
    jfloat mx, jfloat my, jfloat mz, jint hasMag, jlong tsNs) {
    pv_submit_imu_raw(gx, gy, gz, ax, ay, az, mx, my, mz, hasMag, static_cast<int64_t>(tsNs));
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
