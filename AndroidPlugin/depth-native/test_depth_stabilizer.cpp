#include "depth_stabilizer.hpp"

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <limits>
#include <vector>

namespace {

int g_failures = 0;

void check_cond(bool cond, const char* expr, int line) {
    if (!cond) {
        std::fprintf(stderr, "[FAIL] line %d: %s\n", line, expr);
        ++g_failures;
    }
}

#define EXPECT_TRUE(x) check_cond((x), #x, __LINE__)

double region_mean(const std::vector<uint8_t>& img, int w, int x0, int x1, int y0, int y1) {
    double sum = 0.0;
    int count = 0;
    for (int y = y0; y < y1; ++y) {
        for (int x = x0; x < x1; ++x) {
            sum += static_cast<double>(img[static_cast<std::size_t>(y * w + x)]);
            ++count;
        }
    }
    return count > 0 ? (sum / static_cast<double>(count)) : 0.0;
}

void test_polarity_nearer_is_brighter() {
    constexpr int W = 32;
    constexpr int H = 24;
    photon::DepthStabilizer stab(W, H);

    std::vector<float> depth(W * H, 0.0f);
    std::vector<uint8_t> luma(W * H, 120);
    std::vector<uint8_t> out(W * H, 0);

    // Left half far (0.2), right half near (0.9).
    for (int y = 0; y < H; ++y) {
        for (int x = 0; x < W; ++x) {
            depth[y * W + x] = (x < W / 2) ? 0.2f : 0.9f;
        }
    }

    int scene_cut = -1;
    EXPECT_TRUE(stab.process(depth.data(), luma.data(), out.data(), &scene_cut) == 0);
    EXPECT_TRUE(scene_cut == 0);

    // Stay clear of center seam (where 3x3 dilation blends across the boundary).
    const double left_mean = region_mean(out, W, 1, W / 2 - 2, 1, H - 1);
    const double right_mean = region_mean(out, W, W / 2 + 2, W - 1, 1, H - 1);
    EXPECT_TRUE(left_mean < 10.0);
    EXPECT_TRUE(right_mean > 245.0);
    EXPECT_TRUE(right_mean > left_mean + 200.0);
}

void test_scene_cut_immediate_reset() {
    constexpr int W = 32;
    constexpr int H = 24;
    photon::DepthStabilizer stab(W, H);

    std::vector<float> depth_a(W * H, 0.0f);
    std::vector<uint8_t> luma_a(W * H, 30);
    std::vector<float> depth_b(W * H, 0.0f);
    std::vector<uint8_t> luma_b(W * H, 220);
    std::vector<uint8_t> out(W * H, 0);

    for (int y = 0; y < H; ++y) {
        for (int x = 0; x < W; ++x) {
            // Scene A: left near (1.0), right far (0.1)
            depth_a[y * W + x] = (x < W / 2) ? 1.0f : 0.1f;
            // Scene B: left far (0.1), right near (1.0)
            depth_b[y * W + x] = (x < W / 2) ? 0.1f : 1.0f;
        }
    }

    int scene_cut = 0;
    for (int f = 0; f < 8; ++f) {
        EXPECT_TRUE(stab.process(depth_a.data(), luma_a.data(), out.data(), &scene_cut) == 0);
        EXPECT_TRUE(scene_cut == 0);
    }
    EXPECT_TRUE(region_mean(out, W, 1, W / 2 - 2, 1, H - 1) > 245.0);
    EXPECT_TRUE(region_mean(out, W, W / 2 + 2, W - 1, 1, H - 1) < 10.0);

    // Cut abruptly to scene B: history must reset immediately with zero ghosting from scene A.
    EXPECT_TRUE(stab.process(depth_b.data(), luma_b.data(), out.data(), &scene_cut) == 0);
    EXPECT_TRUE(scene_cut == 1);
    EXPECT_TRUE(region_mean(out, W, 1, W / 2 - 2, 1, H - 1) < 10.0);
    EXPECT_TRUE(region_mean(out, W, W / 2 + 2, W - 1, 1, H - 1) > 245.0);
}

void test_flat_and_black_frame_protection() {
    constexpr int W = 32;
    constexpr int H = 24;
    photon::DepthStabilizer stab(W, H);

    std::vector<float> depth(W * H, 0.0f);
    std::vector<uint8_t> luma(W * H, 140);
    std::vector<uint8_t> prev_valid(W * H, 0);
    std::vector<uint8_t> out(W * H, 0);

    for (int y = 0; y < H; ++y) {
        for (int x = 0; x < W; ++x) {
            depth[y * W + x] = static_cast<float>(x) / static_cast<float>(W - 1);
        }
    }

    int scene_cut = 0;
    EXPECT_TRUE(stab.process(depth.data(), luma.data(), prev_valid.data(), &scene_cut) == 0);
    EXPECT_TRUE(scene_cut == 0);

    // Pure black transition frame with flat zero depth.
    std::vector<float> flat_zero(W * H, 0.0f);
    std::vector<uint8_t> black_luma(W * H, 0);
    EXPECT_TRUE(stab.process(flat_zero.data(), black_luma.data(), out.data(), &scene_cut) == 0);
    EXPECT_TRUE(scene_cut == 0);
    EXPECT_TRUE(out == prev_valid);

    // Constant non-zero flat depth frame.
    std::vector<float> flat_const(W * H, 0.42f);
    EXPECT_TRUE(stab.process(flat_const.data(), luma.data(), out.data(), &scene_cut) == 0);
    EXPECT_TRUE(scene_cut == 0);
    EXPECT_TRUE(out == prev_valid);

    // Returning to the same shot must remain smooth without false scene cut.
    EXPECT_TRUE(stab.process(depth.data(), luma.data(), out.data(), &scene_cut) == 0);
    EXPECT_TRUE(scene_cut == 0);
    EXPECT_TRUE(out == prev_valid);
}

// Compare two-frame output to a direct 81-tap reference, including clamped borders.
void check_base_filter(int w, int h) {
    photon::DepthStabilizer stab(w, h);
    std::vector<float> a(w * h), b(w * h), filtered(w * h);
    std::vector<uint8_t> luma(w * h, 100), out(w * h);
    // Both frames have p5=0, p95=1 so only the base EMA changes their values.
    for (int i = 0; i < w * h; ++i) {
        a[i] = ((i * 7 + 3) % 9) / 8.0f;
        b[i] = ((i * 5 + 1) % 9) / 8.0f;
    }
    EXPECT_TRUE(stab.process(a.data(), luma.data(), out.data()) == 0);
    EXPECT_TRUE(stab.process(b.data(), luma.data(), out.data()) == 0);
    auto index = [=](int x, int y) {
        return std::clamp(y, 0, h - 1) * w + std::clamp(x, 0, w - 1);
    };
    for (int y = 0; y < h; ++y) {
        for (int x = 0; x < w; ++x) {
            float delta = 0.0f;
            for (int j = -4; j <= 4; ++j) {
                for (int i = -4; i <= 4; ++i) {
                    int k = index(x + i, y + j);
                    delta += a[k] - b[k];
                }
            }
            int k = index(x, y);
            filtered[k] = std::clamp(b[k] + 0.86f * delta / 81.0f, 0.0f, 1.0f);
        }
    }
    for (int y = 0; y < h; ++y) {
        for (int x = 0; x < w; ++x) {
            float peak = 0.0f;
            for (int j = -1; j <= 1; ++j) {
                for (int i = -1; i <= 1; ++i) {
                    peak = std::max(peak, filtered[index(x + i, y + j)]);
                }
            }
            int k = index(x, y);
            float expected = 255.0f * (0.45f * peak + 0.55f * filtered[k]);
            EXPECT_TRUE(std::fabs(out[k] - expected) <= 0.501f);
        }
    }
}

void test_ema_anti_breathing_and_convergence() {
    check_base_filter(23, 17);
    check_base_filter(5, 4);
    check_base_filter(1, 27);
    constexpr int W = 32;
    constexpr int H = 24;
    photon::DepthStabilizer stab(W, H);

    std::vector<float> base_depth(W * H, 0.0f);
    std::vector<uint8_t> luma(W * H, 100);
    std::vector<uint8_t> out0(W * H, 0);
    std::vector<uint8_t> out_jitter(W * H, 0);
    std::vector<uint8_t> out_converged(W * H, 0);

    // Horizontal ramp in [0.0, 1.0].
    for (int y = 0; y < H; ++y) {
        for (int x = 0; x < W; ++x) {
            base_depth[y * W + x] = static_cast<float>(x) / static_cast<float>(W - 1);
        }
    }

    int scene_cut = 0;
    for (int f = 0; f < 5; ++f) {
        EXPECT_TRUE(stab.process(base_depth.data(), luma.data(), out0.data(), &scene_cut) == 0);
        EXPECT_TRUE(scene_cut == 0);
    }
    const double mid0 = region_mean(out0, W, W / 2 - 2, W / 2 + 2, 2, H - 2);

    // Apply a moderate +0.25 global depth offset within the same shot (simulating monocular scale breathing).
    std::vector<float> shifted_depth(W * H, 0.0f);
    for (std::size_t i = 0; i < shifted_depth.size(); ++i) {
        shifted_depth[i] = base_depth[i] + 0.25f;
    }

    // First shifted frame: EMA bounds partially damp the jump compared to an unsmoothed raw shift,
    // and low-freq EMA prevents full instant jump.
    EXPECT_TRUE(stab.process(shifted_depth.data(), luma.data(), out_jitter.data(), &scene_cut) == 0);
    EXPECT_TRUE(scene_cut == 0);
    const double mid1 = region_mean(out_jitter, W, W / 2 - 2, W / 2 + 2, 2, H - 2);
    // Unsmoothed EMA bounds (fixed old bounds) would jump by ~+64; with EMA damping it should stay well below +45.
    EXPECT_TRUE(mid1 > mid0);
    EXPECT_TRUE(mid1 - mid0 < 45.0);

    // After many steady frames at the shifted offset, ema_p5/ema_p95 and smooth_base converge back near mid0.
    for (int f = 0; f < 40; ++f) {
        EXPECT_TRUE(stab.process(shifted_depth.data(), luma.data(), out_converged.data(), &scene_cut) == 0);
        EXPECT_TRUE(scene_cut == 0);
    }
    const double mid_final = region_mean(out_converged, W, W / 2 - 2, W / 2 + 2, 2, H - 2);
    EXPECT_TRUE(std::fabs(mid_final - mid0) < 3.0);
}

void test_luma_adaptive_base_ema() {
    constexpr int W = 96, H = 16;
    photon::DepthStabilizer stab(W, H);
    std::vector<float> depth(W * H, 0.0f);
    std::vector<uint8_t> luma(W * H, 120), out(W * H);
    // Keep p5/p95 fixed at 0/1. All probes undergo the same uniform depth step.
    for (int y = 0; y < H; ++y) {
        std::fill_n(depth.data() + y * W + W - 8, 8, 1.0f);
    }
    EXPECT_TRUE(stab.process(depth.data(), luma.data(), out.data()) == 0);
    constexpr int changes[] = {0, 4, -10, 16, -24};
    constexpr float alphas[] = {0.14f, 0.14f, 0.25f, 0.36f, 0.36f};
    for (int y = 0; y < H; ++y) {
        std::fill_n(depth.data() + y * W + 8, W - 16, 1.0f);
    }
    // Small patches avoid a scene cut and cover the full dilation neighbourhood.
    for (int i = 0; i < 5; ++i) {
        for (int y = 7; y <= 9; ++y) {
            std::fill_n(luma.data() + y * W + 15 + 16 * i, 3, 120 + changes[i]);
        }
    }
    int cut = -1;
    EXPECT_TRUE(stab.process(depth.data(), luma.data(), out.data(), &cut) == 0);
    EXPECT_TRUE(cut == 0);
    for (int i = 0; i < 5; ++i) {
        EXPECT_TRUE(std::fabs(out[8 * W + 16 + 16 * i] - 255.0f * alphas[i]) <= 0.501f);
    }
    // Once motion stops, all patches must use the static alpha again.
    EXPECT_TRUE(stab.process(depth.data(), luma.data(), out.data(), &cut) == 0);
    for (int i = 0; i < 5; ++i) {
        float expected = alphas[i] + 0.14f * (1.0f - alphas[i]);
        EXPECT_TRUE(std::fabs(out[8 * W + 16 + 16 * i] - 255.0f * expected) <= 0.501f);
    }
}

void test_nan_inf_resilience() {
    constexpr int W = 32;
    constexpr int H = 24;
    photon::DepthStabilizer stab(W, H);

    std::vector<float> depth(W * H, 0.0f);
    std::vector<uint8_t> luma(W * H, 128);
    std::vector<uint8_t> out(W * H, 0);

    for (int y = 0; y < H; ++y) {
        for (int x = 0; x < W; ++x) {
            depth[y * W + x] = (x < W / 2) ? 0.1f : 0.9f;
        }
    }

    // Inject NaN, +Inf, -Inf in isolated pixels.
    depth[0] = std::numeric_limits<float>::quiet_NaN();
    depth[5] = std::numeric_limits<float>::infinity();
    depth[10] = -std::numeric_limits<float>::infinity();
    depth[W * (H - 1) + (W - 1)] = std::numeric_limits<float>::quiet_NaN();

    int scene_cut = 0;
    EXPECT_TRUE(stab.process(depth.data(), luma.data(), out.data(), &scene_cut) == 0);
    EXPECT_TRUE(region_mean(out, W, 2, W / 2 - 2, 2, H - 2) < 15.0);
    EXPECT_TRUE(region_mean(out, W, W / 2 + 2, W - 2, 2, H - 2) > 240.0);

    // Full NaN frame must reuse previous output safely.
    const std::vector<uint8_t> snapshot = out;
    std::vector<float> all_nan(W * H, std::numeric_limits<float>::quiet_NaN());
    EXPECT_TRUE(stab.process(all_nan.data(), luma.data(), out.data(), &scene_cut) == 0);
    EXPECT_TRUE(out == snapshot);

    // Fresh stabilizer receiving an all-NaN first frame must output zeros without crashing.
    photon::DepthStabilizer fresh(W, H);
    std::vector<uint8_t> out_fresh(W * H, 77);
    EXPECT_TRUE(fresh.process(all_nan.data(), luma.data(), out_fresh.data(), &scene_cut) == 0);
    bool all_zero = true;
    for (uint8_t v : out_fresh) {
        if (v != 0) {
            all_zero = false;
            break;
        }
    }
    EXPECT_TRUE(all_zero);
}

void test_flip_y_vertical_symmetry() {
    constexpr int W = 32;
    constexpr int H = 24;
    photon::DepthStabilizer stab0(W, H);
    photon::DepthStabilizer stab1(W, H);

    std::vector<float> depth(W * H, 0.0f);
    std::vector<uint8_t> luma(W * H, 0);
    std::vector<uint8_t> out0(W * H, 0);
    std::vector<uint8_t> out1(W * H, 0);

    // Asymmetric 2D pattern combining vertical gradient + off-center foreground box.
    for (int y = 0; y < H; ++y) {
        for (int x = 0; x < W; ++x) {
            float v = 0.2f * (static_cast<float>(y) / static_cast<float>(H - 1)) +
                      0.1f * (static_cast<float>(x) / static_cast<float>(W - 1));
            if (x >= 4 && x <= 11 && y >= 2 && y <= 7) {
                v += 0.7f;
            }
            depth[y * W + x] = v;
            luma[y * W + x] = static_cast<uint8_t>((x * 5 + y * 9) & 0xFF);
        }
    }

    int cut0 = 0;
    int cut1 = 0;
    for (int f = 0; f < 3; ++f) {
        EXPECT_TRUE(stab0.process(depth.data(), luma.data(), out0.data(), &cut0, false) == 0);
        EXPECT_TRUE(stab1.process(depth.data(), luma.data(), out1.data(), &cut1, true) == 0);
        EXPECT_TRUE(cut0 == cut1);

        for (int y = 0; y < H; ++y) {
            for (int x = 0; x < W; ++x) {
                const uint8_t a = out0[static_cast<std::size_t>(y * W + x)];
                const uint8_t b = out1[static_cast<std::size_t>((H - 1 - y) * W + x)];
                if (a != b) {
                    EXPECT_TRUE(a == b);
                    return;
                }
            }
        }
    }
}

void test_foreground_gentle_dilation() {
    constexpr int W = 32;
    constexpr int H = 24;
    photon::DepthStabilizer stab(W, H);

    std::vector<float> depth(W * H, 0.0f);
    std::vector<uint8_t> luma(W * H, 90);
    std::vector<uint8_t> out(W * H, 0);

    // Fill a 10x10 bright block so p95 is 1.0 and p5 is 0.0, plus an isolated foreground pixel.
    for (int y = 2; y < 12; ++y) {
        for (int x = 2; x < 12; ++x) {
            depth[y * W + x] = 1.0f;
        }
    }
    const int cx = 24;
    const int cy = 16;
    depth[cy * W + cx] = 1.0f;

    EXPECT_TRUE(stab.process(depth.data(), luma.data(), out.data(), nullptr) == 0);
    EXPECT_TRUE(out[cy * W + cx] >= 250);
    // Direct 3x3 neighbor of foreground pixel should be dilated (0.45 * 255 rounds to 115).
    EXPECT_TRUE(out[cy * W + (cx + 1)] == 115);
    // Pixel 2 away should stay dark background (0).
    EXPECT_TRUE(out[cy * W + (cx + 2)] == 0);
}

}  // namespace

int main() {
    test_polarity_nearer_is_brighter();
    test_scene_cut_immediate_reset();
    test_flat_and_black_frame_protection();
    test_ema_anti_breathing_and_convergence();
    test_luma_adaptive_base_ema();
    test_nan_inf_resilience();
    test_flip_y_vertical_symmetry();
    test_foreground_gentle_dilation();

    if (g_failures == 0) {
        std::printf("ALL DepthStabilizer tests PASSED (8/8 suites).\n");
        return 0;
    }
    std::fprintf(stderr, "DepthStabilizer tests FAILED with %d failure(s).\n", g_failures);
    return 1;
}
