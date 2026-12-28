#pragma once

#include <cstdint>

#ifdef __cplusplus
extern "C" {
#endif

// Result layout shared with Unity C# (sequential, 4-byte aligned, 36 bytes total).
struct PvTarget {
    int32_t id;
    float x;          // normalized center X in [0..1]
    float y;          // normalized center Y in [0..1]
    float w;          // normalized width in [0..1]
    float h;          // normalized height in [0..1]
    float distance_m; // pinhole estimate from reference player height
    float confidence; // [0..1]
    int32_t team_tag; // -1 = unknown, 0 = alpha/ally, 1 = bravo/enemy
    float vx;         // normalized velocity X per second
    float vy;         // normalized velocity Y per second
};

struct PvFrameMeta {
    int32_t width;
    int32_t height;
    int32_t row_stride;
    int32_t rotation_deg;
    float focal_length_px;
    float ref_height_m;
    int64_t timestamp_ns;
};

// Obstacle material classes (matches server-side penetration table in LanServerCore).
enum PvObstacleKind : int32_t {
    PV_OBS_OPEN = 0,
    PV_OBS_WALL_CONCRETE = 1,
    PV_OBS_VEHICLE_METAL = 2,
    PV_OBS_VEHICLE_GLASS = 3,
    PV_OBS_WOOD_FURNITURE = 4,
    PV_OBS_FOLIAGE = 5,
    PV_OBS_PERSON = 6
};

// Fixed-size lock-free occlusion snapshot at the center reticle (32 bytes, 4-byte aligned).
struct PvOcclusionInfo {
    int32_t kind;            // PvObstacleKind
    float confidence;        // [0..1], reduced automatically on dark/blurry frames
    float estimated_dist_m;  // approximate cover distance (0 = unknown)
    float frame_age_ms;      // age of the analyzed frame in ms
    float blur_score;        // Laplacian energy proxy (>18 = sharp, <8 = motion-blur)
    float edge_density;      // horizontal/vertical edge strength at reticle
    int32_t is_occluded;     // 1 when reticle/lower-body appears blocked by solid cover
    int32_t from_cache;      // 1 when served from short-lived IMU-compensated cache
};

struct PvStats {
    int32_t target_hz;      // adaptive target rate (6..15 Hz)
    int32_t thermal_tier;   // 0 = normal, 1 = moderate, 2 = hot/low-mem
    float last_infer_ms;
    float avg_luma;
    int32_t target_count;
    int32_t frames_processed;
};

// Lifecycle
void pv_init(float ref_height_m);
void pv_shutdown();
void pv_set_team_colors(float alpha_hue_deg, float bravo_hue_deg, float hue_tolerance_deg);
void pv_set_thermal_tier(int32_t tier, int32_t low_memory);
void pv_set_ref_height(float ref_height_m);

// Idea 1: zero-copy plane Y/U/V submission (caller keeps buffer alive during call or worker copies only downscaled buffer)
void pv_submit_yuv_plane(const uint8_t* y_ptr, const uint8_t* u_ptr, const uint8_t* v_ptr,
                         int32_t uv_stride, int32_t uv_pixel_stride, const PvFrameMeta* meta);

// Idea 7: IMU delta compensation (degrees since previous frame)
void pv_submit_imu(float yaw_delta_deg, float pitch_delta_deg, int64_t timestamp_ns);

// Idea 4: lock-free snapshot fetch for Unity render thread (60 FPS)
int32_t pv_get_latest_targets(PvTarget* out_targets, int32_t max_count, PvStats* out_stats);

// Phase 3: lock-free occlusion query at the center reticle (wall, vehicle, glass, wood, foliage).
int32_t pv_get_occlusion(PvOcclusionInfo* out_occ);

// Idea 3: optional external detector callback (ncnn / TFLite INT8 plugin hook)
typedef int32_t (*PvExternalDetectorFn)(const uint8_t* gray_wxh, int32_t w, int32_t h,
                                        PvTarget* out_boxes, int32_t max_boxes, void* user_ctx);
void pv_register_external_detector(PvExternalDetectorFn fn, void* user_ctx);

// Phase 3: optional external semantic segmentation / monocular depth hook (ncnn / TFLite INT8)
typedef int32_t (*PvExternalObstacleFn)(const uint8_t* gray_wxh, int32_t w, int32_t h,
                                        PvOcclusionInfo* out_occ, void* user_ctx);
void pv_register_external_obstacle_analyzer(PvExternalObstacleFn fn, void* user_ctx);

#ifdef __cplusplus
}
#endif
