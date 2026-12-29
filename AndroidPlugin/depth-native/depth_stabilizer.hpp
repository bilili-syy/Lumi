#ifndef PHOTON_DEPTH_STABILIZER_HPP
#define PHOTON_DEPTH_STABILIZER_HPP

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <vector>

namespace photon {

// Pure C++17 temporal depth stabilizer with zero heap allocations during process().
// Input: raw relative inverse depth (larger = nearer) and matching grayscale luma [0..255].
// Output: stabilized nearness map in R8 (255 = nearest, 0 = farthest).
class DepthStabilizer {
public:
    static constexpr float kFlatSpanThreshold = 1e-4f;
    static constexpr float kBoundsEmaAlpha = 0.20f;
    static constexpr float kStaticEmaAlpha = 0.14f;
    static constexpr float kMotionEmaAlpha = 0.36f;
    static constexpr float kForegroundDilationWeight = 0.45f;

    // Scene cut thresholds tuned for fast-cut short videos (e.g. Douyin).
    static constexpr float kSceneCutMadHigh = 0.30f;
    static constexpr float kSceneCutMadMid = 0.20f;
    static constexpr float kSceneCutHistL1Mid = 0.35f;
    static constexpr float kSceneCutHistL1High = 0.70f;
    static constexpr float kSceneCutBhattHigh = 0.30f;

    DepthStabilizer() = default;

    explicit DepthStabilizer(int width, int height) {
        init(width, height);
    }

    bool init(int width, int height) {
        if (width <= 0 || height <= 0 || width > 4096 || height > 4096) {
            width_ = 0;
            height_ = 0;
            return false;
        }
        width_ = width;
        height_ = height;
        const std::size_t n = static_cast<std::size_t>(width_) * static_cast<std::size_t>(height_);

        clean_depth_.assign(n, 0.0f);
        scratch_.assign(n, 0.0f);
        norm_.assign(n, 0.0f);
        cur_base_.assign(n, 0.0f);
        smooth_base_.assign(n, 0.0f);
        filtered_.assign(n, 0.0f);
        prev_luma_.assign(n, 0);
        prev_output_.assign(n, 0);
        reset();
        return true;
    }

    void reset() {
        has_prev_luma_ = false;
        has_ema_bounds_ = false;
        has_smooth_base_ = false;
        has_prev_output_ = false;
        ema_p5_ = 0.0f;
        ema_p95_ = 1.0f;
        prev_hist_.fill(0.0f);
    }

    int width() const { return width_; }
    int height() const { return height_; }

    // Processes one frame. Zero dynamic allocations.
    // Returns 0 on success, non-zero on invalid arguments.
    int process(
        const float* raw_inv_depth,
        const uint8_t* luma,
        uint8_t* out_near_r8,
        int* out_scene_cut = nullptr,
        bool flip_y_output = false)
    {
        if (out_scene_cut != nullptr) {
            *out_scene_cut = 0;
        }
        if (width_ <= 0 || height_ <= 0 || raw_inv_depth == nullptr || luma == nullptr || out_near_r8 == nullptr) {
            return -1;
        }

        const std::size_t n = static_cast<std::size_t>(width_) * static_cast<std::size_t>(height_);

        // 1. Sanitize NaN/Inf and gather finite values into scratch_ for exact O(N) percentiles.
        std::size_t valid_count = 0;
        float min_finite = 0.0f;
        bool has_finite = false;

        for (std::size_t i = 0; i < n; ++i) {
            const float v = raw_inv_depth[i];
            if (std::isfinite(v)) {
                clean_depth_[i] = v;
                scratch_[valid_count++] = v;
                if (!has_finite || v < min_finite) {
                    min_finite = v;
                    has_finite = true;
                }
            }
        }

        // Fill non-finite slots with min_finite (farthest safe depth) so they never corrupt filtering.
        if (valid_count < n) {
            const float fallback = has_finite ? min_finite : 0.0f;
            for (std::size_t i = 0; i < n; ++i) {
                if (!std::isfinite(raw_inv_depth[i])) {
                    clean_depth_[i] = fallback;
                }
            }
        }

        // 2. Compute 5th and 95th percentiles in O(N) using std::nth_element on preallocated scratch_.
        float raw_p5 = 0.0f;
        float raw_p95 = 0.0f;
        float raw_span = 0.0f;
        if (valid_count > 0) {
            const std::size_t idx5 = std::min(
                static_cast<std::size_t>(0.05f * static_cast<float>(valid_count - 1)),
                valid_count - 1);
            const std::size_t idx95 = std::max(
                idx5,
                std::min(
                    static_cast<std::size_t>(0.95f * static_cast<float>(valid_count - 1)),
                    valid_count - 1));

            std::nth_element(
                scratch_.begin(),
                scratch_.begin() + static_cast<std::ptrdiff_t>(idx5),
                scratch_.begin() + static_cast<std::ptrdiff_t>(valid_count));
            raw_p5 = scratch_[idx5];

            std::nth_element(
                scratch_.begin() + static_cast<std::ptrdiff_t>(idx5),
                scratch_.begin() + static_cast<std::ptrdiff_t>(idx95),
                scratch_.begin() + static_cast<std::ptrdiff_t>(valid_count));
            raw_p95 = scratch_[idx95];

            if (!std::isfinite(raw_p5) || !std::isfinite(raw_p95)) {
                raw_p5 = 0.0f;
                raw_p95 = 0.0f;
            }
            raw_span = raw_p95 - raw_p5;
        }

        // 3. Flat-frame / black-screen protection:
        // If depth range collapsed (or all NaN/Inf), reuse previous stabilized output without
        // disturbing temporal history or false-triggering a scene reset.
        if (valid_count == 0 || raw_span < kFlatSpanThreshold) {
            if (has_prev_output_) {
                write_output_from_buffer(prev_output_.data(), out_near_r8, flip_y_output);
            } else {
                std::fill(out_near_r8, out_near_r8 + n, static_cast<uint8_t>(0));
            }
            return 0;
        }

        // 4. Scene cut detection via frame-to-frame luma MAD + 16-bin histogram L1 & Bhattacharyya distance.
        std::array<float, 16> cur_hist{};
        std::array<uint32_t, 16> hist_counts{};
        uint64_t abs_diff_sum = 0;

        if (has_prev_luma_) {
            for (std::size_t i = 0; i < n; ++i) {
                const uint8_t cur_y = luma[i];
                ++hist_counts[cur_y >> 4];
                const int diff = static_cast<int>(cur_y) - static_cast<int>(prev_luma_[i]);
                abs_diff_sum += static_cast<uint64_t>(diff >= 0 ? diff : -diff);
            }
        } else {
            for (std::size_t i = 0; i < n; ++i) {
                ++hist_counts[luma[i] >> 4];
            }
        }

        const float inv_n = 1.0f / static_cast<float>(n);
        for (std::size_t b = 0; b < 16; ++b) {
            cur_hist[b] = static_cast<float>(hist_counts[b]) * inv_n;
        }

        bool scene_cut = false;
        if (has_prev_luma_) {
            const float mad = static_cast<float>(abs_diff_sum) * (inv_n / 255.0f);
            float hist_l1 = 0.0f;
            float bhatt_coeff = 0.0f;
            for (std::size_t b = 0; b < 16; ++b) {
                hist_l1 += std::fabs(cur_hist[b] - prev_hist_[b]);
                bhatt_coeff += std::sqrt(std::max(0.0f, cur_hist[b] * prev_hist_[b]));
            }
            const float bhatt_dist = -std::log(std::max(bhatt_coeff, 1e-6f));

            if (mad > kSceneCutMadHigh ||
                hist_l1 > kSceneCutHistL1High ||
                bhatt_dist > kSceneCutBhattHigh ||
                (mad > kSceneCutMadMid && hist_l1 > kSceneCutHistL1Mid)) {
                scene_cut = true;
            }
        }

        if (scene_cut) {
            has_ema_bounds_ = false;
            has_smooth_base_ = false;
            if (out_scene_cut != nullptr) {
                *out_scene_cut = 1;
            }
        }

        // 5. EMA smoothing of p5/p95 bounds within the same shot (anti-breathing),
        // with immediate reset on scene cut or large abrupt range jump.
        if (!has_ema_bounds_) {
            ema_p5_ = raw_p5;
            ema_p95_ = raw_p95;
            has_ema_bounds_ = true;
        } else {
            const float old_span = std::max(ema_p95_ - ema_p5_, kFlatSpanThreshold);
            const float bound_shift = std::max(std::fabs(raw_p5 - ema_p5_), std::fabs(raw_p95 - ema_p95_));
            const bool large_jump =
                (bound_shift > 0.65f * old_span) ||
                (raw_span > 2.2f * old_span) ||
                (raw_span < 0.45f * old_span);

            if (large_jump) {
                ema_p5_ = raw_p5;
                ema_p95_ = raw_p95;
            } else {
                ema_p5_ = kBoundsEmaAlpha * raw_p5 + (1.0f - kBoundsEmaAlpha) * ema_p5_;
                ema_p95_ = kBoundsEmaAlpha * raw_p95 + (1.0f - kBoundsEmaAlpha) * ema_p95_;
            }
        }

        const float denom = std::max(ema_p95_ - ema_p5_, kFlatSpanThreshold);
        const float inv_denom = 1.0f / denom;
        for (std::size_t i = 0; i < n; ++i) {
            const float t = (clean_depth_[i] - ema_p5_) * inv_denom;
            norm_[i] = clamp01(t);
        }

        // 6. Frequency-split temporal filter:
        // 9x9 box blur extracts low-frequency base; apply luma-adaptive EMA only to the base,
        // preserving 100% of high-frequency edges (norm - base).
        // Percentiles are finished, so scratch_ can hold the horizontal pass.
        box_blur_9x9(norm_.data(), scratch_.data(), cur_base_.data(), width_, height_);

        if (!has_smooth_base_) {
            std::copy(cur_base_.begin(), cur_base_.end(), smooth_base_.begin());
            has_smooth_base_ = true;
        } else {
            for (std::size_t i = 0; i < n; ++i) {
                const int delta = std::abs(int(luma[i]) - int(prev_luma_[i]));
                const float motion = std::clamp((delta - 4) / 12.0f, 0.0f, 1.0f);
                const float alpha = kStaticEmaAlpha + motion * (kMotionEmaAlpha - kStaticEmaAlpha);
                smooth_base_[i] += alpha * (cur_base_[i] - smooth_base_[i]);
            }
        }
        // Both scene detection and the base filter need the previous valid frame.
        std::copy(luma, luma + n, prev_luma_.begin());
        prev_hist_ = cur_hist;
        has_prev_luma_ = true;

        for (std::size_t i = 0; i < n; ++i) {
            const float detail = norm_[i] - cur_base_[i];
            filtered_[i] = clamp01(smooth_base_[i] + detail);
        }

        // 7. Gentle foreground dilation (0.45 * max3x3 + 0.55 * cur) to reduce stereo edge seams,
        // quantize to R8 [0..255], cache upright result, and write to output with optional vertical flip.
        const float keep_weight = 1.0f - kForegroundDilationWeight;
        for (int y = 0; y < height_; ++y) {
            const int y0 = (y > 0) ? (y - 1) : 0;
            const int y1 = y;
            const int y2 = (y + 1 < height_) ? (y + 1) : (height_ - 1);

            const float* row0 = filtered_.data() + static_cast<std::size_t>(y0) * static_cast<std::size_t>(width_);
            const float* row1 = filtered_.data() + static_cast<std::size_t>(y1) * static_cast<std::size_t>(width_);
            const float* row2 = filtered_.data() + static_cast<std::size_t>(y2) * static_cast<std::size_t>(width_);

            const int dst_y = flip_y_output ? (height_ - 1 - y) : y;
            uint8_t* dst_row = out_near_r8 + static_cast<std::size_t>(dst_y) * static_cast<std::size_t>(width_);
            uint8_t* prev_row = prev_output_.data() + static_cast<std::size_t>(y) * static_cast<std::size_t>(width_);

            for (int x = 0; x < width_; ++x) {
                const int x0 = (x > 0) ? (x - 1) : 0;
                const int x1 = x;
                const int x2 = (x + 1 < width_) ? (x + 1) : (width_ - 1);

                float m = row0[x0];
                m = std::max(m, row0[x1]);
                m = std::max(m, row0[x2]);
                m = std::max(m, row1[x0]);
                m = std::max(m, row1[x1]);
                m = std::max(m, row1[x2]);
                m = std::max(m, row2[x0]);
                m = std::max(m, row2[x1]);
                m = std::max(m, row2[x2]);

                const float blended = clamp01(kForegroundDilationWeight * m + keep_weight * row1[x1]);
                const uint8_t q = static_cast<uint8_t>(blended * 255.0f + 0.5f);
                prev_row[x] = q;
                dst_row[x] = q;
            }
        }

        has_prev_output_ = true;
        return 0;
    }

private:
    static inline float clamp01(float v) {
        if (!std::isfinite(v) || v <= 0.0f) {
            return 0.0f;
        }
        if (v >= 1.0f) {
            return 1.0f;
        }
        return v;
    }

    // Replicate the end pixels even when the line is shorter than the kernel.
    static void blur_line(const float* src, float* dst, int length, int stride) {
        constexpr int radius = 4;
        float sum = (radius + 1) * src[0];
        for (int i = 1; i <= radius; ++i) {
            sum += src[std::min(i, length - 1) * stride];
        }
        dst[0] = sum / 9.0f;
        for (int i = 1; i < length; ++i) {
            const int entering = std::min(i + radius, length - 1);
            const int leaving = std::max(i - radius - 1, 0);
            sum += src[entering * stride] - src[leaving * stride];
            dst[i * stride] = sum / 9.0f;
        }
    }

    static void box_blur_9x9(const float* src, float* tmp, float* dst, int w, int h) {
        for (int y = 0; y < h; ++y) {
            blur_line(src + y * w, tmp + y * w, w, 1);
        }
        for (int x = 0; x < w; ++x) {
            blur_line(tmp + x, dst + x, h, w);
        }
    }

    void write_output_from_buffer(const uint8_t* src_upright, uint8_t* dst, bool flip_y_output) const {
        const std::size_t row_bytes = static_cast<std::size_t>(width_);
        if (!flip_y_output) {
            std::copy(src_upright, src_upright + row_bytes * static_cast<std::size_t>(height_), dst);
            return;
        }
        for (int y = 0; y < height_; ++y) {
            const uint8_t* src_row = src_upright + static_cast<std::size_t>(y) * row_bytes;
            uint8_t* dst_row = dst + static_cast<std::size_t>(height_ - 1 - y) * row_bytes;
            std::copy(src_row, src_row + row_bytes, dst_row);
        }
    }

    int width_ = 0;
    int height_ = 0;

    bool has_prev_luma_ = false;
    bool has_ema_bounds_ = false;
    bool has_smooth_base_ = false;
    bool has_prev_output_ = false;

    float ema_p5_ = 0.0f;
    float ema_p95_ = 1.0f;

    std::array<float, 16> prev_hist_{};
    std::vector<float> clean_depth_;
    std::vector<float> scratch_;
    std::vector<float> norm_;
    std::vector<float> cur_base_;
    std::vector<float> smooth_base_;
    std::vector<float> filtered_;
    std::vector<uint8_t> prev_luma_;
    std::vector<uint8_t> prev_output_;
};

}  // namespace photon

#endif /* PHOTON_DEPTH_STABILIZER_HPP */
