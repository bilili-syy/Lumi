package com.photonvr.douyin;

import android.graphics.SurfaceTexture;
import android.media.AudioAttributes;
import android.media.MediaPlayer;
import android.opengl.EGL14;
import android.opengl.EGLConfig;
import android.opengl.EGLContext;
import android.opengl.EGLDisplay;
import android.opengl.EGLSurface;
import android.opengl.GLES11Ext;
import android.opengl.GLES20;
import android.opengl.GLES30;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.SystemClock;
import android.view.Surface;

import ink.pengfei.douyin.util.Diag;

import java.nio.Buffer;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.ThreadFactory;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicLong;

/**
 * Native Android HLS live-stream player for Unity (Vulkan & OpenGL ES compatible, zero third-party deps).
 *
 * Uses android.media.MediaPlayer (NuPlayer + native HLS/M3U8 parser + hardware MediaCodec + direct AudioTrack)
 * outputting frames to a SurfaceTexture backed by a dedicated offscreen EGL14/GLES30 (ES20 fallback) thread.
 * Frames are converted from GL_TEXTURE_EXTERNAL_OES into an RGBA8888 FBO (max dimension 3840, even dims),
 * read bottom-to-top via async dual PBOs (sync first frame / ES20 fallback) into triple-buffered direct
 * ByteBuffers so Unity uploads frames with zero managed allocations and upright Y-orientation.
 */
public final class AndroidLivePlayer {
    private static final int MAX_FRAME_DIM = 3840;
    private static final int FALLBACK_FRAME_DIM_2K = 2560;
    private static final int FALLBACK_FRAME_DIM_1080 = 1920;
    private static final int HIGH_FPS_MAX_DIM = 2560;
    private static final long MIN_FRAME_INTERVAL_NS = 16_000_000L; // ~60fps for <=2K streams without cadence judder
    private static final long ULTRA_HD_FRAME_INTERVAL_NS = 33_000_000L; // ~30fps for >2K/4K to protect PBO bandwidth
    private static final long RELEASE_TIMEOUT_MS = 1500L;
    private static final long SURFACE_SYNC_TIMEOUT_MS = 400L;
    private static final int SLOT_COUNT = 3;

    // State DirectByteBuffer (12 x int32, native little-endian) layout:
    static final int FLAG_PREPARED = 1;
    static final int FLAG_PLAYING = 2;
    static final int FLAG_ENDED = 4;
    static final int FLAG_HAS_ERROR = 8;
    static final int FLAG_DIRECT_SURFACE_ACTIVE = 16;
    static final int FLAG_DIRECT_FIRST_FRAME = 32;

    static final int STATE_FLAGS = 0;
    static final int STATE_FRAME_SEQ = 1;
    static final int STATE_FRAME_WIDTH = 2;
    static final int STATE_FRAME_HEIGHT = 3;
    static final int STATE_VIDEO_WIDTH = 4;
    static final int STATE_VIDEO_HEIGHT = 5;
    static final int STATE_GENERATION = 6;
    static final int STATE_SLOT_EPOCH = 7;
    static final int STATE_PINNED_SEQ = 8;
    static final int STATE_PINNED_WIDTH = 9;
    static final int STATE_PINNED_HEIGHT = 10;
    static final int STATE_PINNED_BYTES = 11;
    static final int STATE_MILLI_FPS = 12;

    private static final ExecutorService TEARDOWN_EXECUTOR = createTeardownExecutor();

    private static ExecutorService createTeardownExecutor() {
        ThreadPoolExecutor exec = new ThreadPoolExecutor(
                4,
                4,
                30L,
                TimeUnit.SECONDS,
                new LinkedBlockingQueue<Runnable>(),
                new ThreadFactory() {
                    private final AtomicInteger idx = new AtomicInteger(1);

                    @Override
                    public Thread newThread(Runnable r) {
                        Thread t = new Thread(r, "PhotonVR-LiveTeardown-" + idx.getAndIncrement());
                        t.setDaemon(true);
                        return t;
                    }
                });
        exec.allowCoreThreadTimeOut(true);
        return exec;
    }

    // Fullscreen quad: NDC (-1,-1) bottom-left -> UV (0,0), NDC (+1,+1) top-right -> UV (1,1).
    // SurfaceTexture.getTransformMatrix maps GL UV (0,0)=bottom-left .. (1,1)=top-right to upright video.
    // glReadPixels reads FBO rows bottom-to-top, matching Unity Texture2D.LoadRawTextureData directly.
    private static final float[] QUAD_COORDS = {
            -1.0f, -1.0f, 0.0f, 0.0f,
             1.0f, -1.0f, 1.0f, 0.0f,
            -1.0f,  1.0f, 0.0f, 1.0f,
             1.0f,  1.0f, 1.0f, 1.0f
    };

    private static final String VERTEX_SHADER =
            "attribute vec2 aPos;\n"
                    + "attribute vec2 aTexCoord;\n"
                    + "uniform mat4 uTexMatrix;\n"
                    + "varying vec2 vTexCoord;\n"
                    + "void main() {\n"
                    + "  gl_Position = vec4(aPos, 0.0, 1.0);\n"
                    + "  vTexCoord = (uTexMatrix * vec4(aTexCoord, 0.0, 1.0)).xy;\n"
                    + "}\n";

    private static final String FRAGMENT_SHADER =
            "#extension GL_OES_EGL_image_external : require\n"
                    + "precision mediump float;\n"
                    + "uniform samplerExternalOES sTexture;\n"
                    + "varying vec2 vTexCoord;\n"
                    + "void main() {\n"
                    + "  gl_FragColor = texture2D(sTexture, vTexCoord);\n"
                    + "}\n";

    private final Object threadLock = new Object();
    private final Object slotLock = new Object();
    private final AtomicInteger generation = new AtomicInteger(0);
    private final AtomicInteger frameSeq = new AtomicInteger(0);

    // Zero-alloc native state buffer (12 x int32, native little-endian) read directly by Unity.
    private final ByteBuffer stateBuffer = ByteBuffer.allocateDirect(13 * 4).order(ByteOrder.nativeOrder());

    // Triple-buffered direct RGBA frame slots (guarded by slotLock; never held during GL readback or copy).
    private final ByteBuffer[] slotBuffers = new ByteBuffer[SLOT_COUNT];
    private int slotBufferEpoch = 0;
    private int readySlot = -1;
    private int pinnedSlot = -1;
    private int readySeq = 0;
    private int readyGen = 0;
    private int readyFrameWidth = 0;
    private int readyFrameHeight = 0;
    private int readyByteCount = 0;

    private HandlerThread glThread;
    private Handler glHandler;
    private volatile boolean released = false;

    // Published player state (written on glHandler or under reset, mirrored into stateBuffer)
    private volatile boolean prepared = false;
    private volatile boolean playing = false;
    private volatile boolean ended = false;
    private volatile boolean userPaused = false;
    private volatile float volume = 1.0f;
    private volatile String errorMessage = "";
    private volatile int videoWidth = 0;
    private volatile int videoHeight = 0;
    private volatile int targetFrameWidth = 0;
    private volatile int targetFrameHeight = 0;

    // Phase C direct Android Surface output state (external Surface is owned by OpenXR swapchain — NEVER release it!)
    private volatile boolean directSurfaceActive = false;
    private volatile boolean directFirstFrame = false;
    private volatile int directSurfaceGen = 0;
    private volatile int directBoundMediaGen = 0;
    private final AtomicLong readbackFrameCount = new AtomicLong(0L);
    private final AtomicInteger directBindCount = new AtomicInteger(0);
    private final AtomicInteger directUnbindCount = new AtomicInteger(0);

    // GL-thread-only state
    private MediaPlayer mediaPlayer;
    private int activeMediaGen = 0;
    private boolean firstFrameLogged = false;
    private boolean directFirstFrameLogged = false;
    private long lastReadbackNs = 0L;
    private boolean pendingFrameRender = false;
    private Surface externalSurface;
    private int externalSurfaceGen = 0;

    private EGLDisplay eglDisplay = EGL14.EGL_NO_DISPLAY;
    private EGLContext eglContext = EGL14.EGL_NO_CONTEXT;
    private EGLSurface eglSurface = EGL14.EGL_NO_SURFACE;
    private boolean useGles3 = false;
    private int glProgram = 0;
    private int aPosLoc = -1;
    private int aTexCoordLoc = -1;
    private int uTexMatrixLoc = -1;
    private int sTextureLoc = -1;
    private int oesTexId = 0;
    private int fboId = 0;
    private int fboTexId = 0;
    private int fboWidth = 0;
    private int fboHeight = 0;
    private final int[] pboIds = new int[2];
    private int pboSize = 0;
    private int pboWriteIndex = 0;
    private boolean pboHasPending = false;
    private int pboPendingGen = 0;
    private int pboPendingWidth = 0;
    private int pboPendingHeight = 0;
    private FloatBuffer quadBuffer;
    private final float[] stMatrix = new float[16];
    private SurfaceTexture surfaceTexture;
    private Surface surface;

    private final Runnable deferredRenderRunnable = new Runnable() {
        @Override
        public void run() {
            pendingFrameRender = false;
            renderCurrentSurfaceTextureOnGlThread(true);
        }
    };

    public AndroidLivePlayer() {
        // Lazy GL thread initialization on first prepare() so unused instances allocate zero threads/EGL contexts.
    }

    public void prepare(final String url) {
        prepare(url, true);
    }

    public void prepare(final String url, final boolean autoPlay) {
        final String targetUrl = url == null ? "" : url.trim();
        final int gen;
        synchronized (slotLock) {
            if (released) return;
            gen = generation.incrementAndGet();
            prepared = false;
            playing = false;
            ended = false;
            userPaused = !autoPlay;
            errorMessage = "";
            videoWidth = 0;
            videoHeight = 0;
            targetFrameWidth = 0;
            targetFrameHeight = 0;
            directFirstFrame = false;
            clearReadyFrameLocked();
        }

        if (targetUrl.isEmpty()) {
            synchronized (slotLock) {
                if (!released && gen == generation.get()) {
                    errorMessage = "Empty live stream URL";
                    syncStateBufferLocked();
                }
            }
            Diag.w("live-player", "prepare rejected: empty url");
            return;
        }

        Handler h = ensureGlHandler();
        if (h == null) {
            synchronized (slotLock) {
                if (!released && gen == generation.get()) {
                    errorMessage = "Live player thread unavailable";
                    syncStateBufferLocked();
                }
            }
            return;
        }

        h.post(new Runnable() {
            @Override
            public void run() {
                prepareOnGlThread(gen, targetUrl);
            }
        });
    }

    public void play() {
        if (released) return;
        userPaused = false;
        final int gen = generation.get();
        Handler h = getGlHandler();
        if (h == null) return;
        h.post(new Runnable() {
            @Override
            public void run() {
                if (released || gen != generation.get() || mediaPlayer == null || !prepared || ended || userPaused) {
                    return;
                }
                try {
                    mediaPlayer.setVolume(volume, volume);
                    if (userPaused || gen != generation.get()) return;
                    if (!mediaPlayer.isPlaying()) {
                        mediaPlayer.start();
                    }
                    synchronized (slotLock) {
                        if (released || gen != generation.get()) return;
                        playing = true;
                        syncStateBufferLocked();
                    }
                } catch (Exception e) {
                    handleRuntimeErrorOnGlThread(gen, "play failed: " + safeMsg(e));
                }
            }
        });
    }

    public void pause() {
        if (released) return;
        userPaused = true;
        final int gen = generation.get();
        Handler h = getGlHandler();
        if (h == null) return;
        h.post(new Runnable() {
            @Override
            public void run() {
                if (released || gen != generation.get() || mediaPlayer == null) {
                    return;
                }
                try {
                    if (mediaPlayer.isPlaying()) {
                        mediaPlayer.pause();
                    }
                } catch (Exception ignored) {
                }
                synchronized (slotLock) {
                    if (released || gen != generation.get()) return;
                    playing = false;
                    syncStateBufferLocked();
                }
            }
        });
    }

    public void stop() {
        synchronized (slotLock) {
            if (released) return;
            generation.incrementAndGet();
            prepared = false;
            playing = false;
            ended = false;
            userPaused = false;
            errorMessage = "";
            videoWidth = 0;
            videoHeight = 0;
            targetFrameWidth = 0;
            targetFrameHeight = 0;
            directFirstFrame = false;
            clearReadyFrameLocked();
        }

        Handler h = getGlHandler();
        if (h == null) return;
        h.post(new Runnable() {
            @Override
            public void run() {
                h.removeCallbacks(deferredRenderRunnable);
                pendingFrameRender = false;
                releaseMediaPlayerOnGlThread();
            }
        });
    }

    public void release() {
        synchronized (slotLock) {
            if (released) return;
            released = true;
            generation.incrementAndGet();
            prepared = false;
            playing = false;
            ended = false;
            userPaused = false;
            errorMessage = "";
            videoWidth = 0;
            videoHeight = 0;
            targetFrameWidth = 0;
            targetFrameHeight = 0;
            directSurfaceActive = false;
            directFirstFrame = false;
            directSurfaceGen = 0;
            directBoundMediaGen = 0;
            clearReadyFrameLocked();
        }

        final HandlerThread threadToQuit;
        final Handler handlerToUse;
        synchronized (threadLock) {
            threadToQuit = glThread;
            handlerToUse = glHandler;
            glThread = null;
            glHandler = null;
        }
        if (handlerToUse != null) {
            final CountDownLatch latch = new CountDownLatch(1);
            boolean posted = handlerToUse.post(new Runnable() {
                @Override
                public void run() {
                    try {
                        handlerToUse.removeCallbacks(deferredRenderRunnable);
                        pendingFrameRender = false;
                        // Unbind external Surface without releasing it (owned by OpenXR swapchain).
                        externalSurface = null;
                        externalSurfaceGen = 0;
                        directFirstFrameLogged = false;
                        releaseMediaPlayerOnGlThread();
                        releaseGlResourcesOnGlThread();
                    } finally {
                        latch.countDown();
                    }
                }
            });
            if (posted) {
                try {
                    latch.await(RELEASE_TIMEOUT_MS, TimeUnit.MILLISECONDS);
                } catch (InterruptedException ignored) {
                    Thread.currentThread().interrupt();
                }
            }
        }
        if (threadToQuit != null) {
            try {
                threadToQuit.quitSafely();
            } catch (Exception ignored) {
            }
        }
    }

    public void setVolume(float vol) {
        final float clamped = Float.isNaN(vol) ? 0f : Math.max(0f, Math.min(1f, vol));
        volume = clamped;
        if (released) return;
        Handler h = getGlHandler();
        if (h == null) return;
        h.post(new Runnable() {
            @Override
            public void run() {
                if (!released && mediaPlayer != null) {
                    try {
                        mediaPlayer.setVolume(clamped, clamped);
                    } catch (Exception ignored) {
                    }
                }
            }
        });
    }

    /**
     * Binds an external OpenXR Composition Layer android.view.Surface to the active MediaPlayer
     * on the MediaPlayer/GL thread, stopping SurfaceTexture FBO/glReadPixels readback while active.
     * Ownership: the external Surface is owned by the OpenXR swapchain and is NEVER released here.
     */
    public boolean setExternalSurface(final Object surfaceObj, final int surfaceGen, final int expectedGeneration) {
        if (released || surfaceObj == null || !(surfaceObj instanceof Surface) || surfaceGen <= 0) {
            return false;
        }
        final Surface extSurface = (Surface) surfaceObj;
        if (!extSurface.isValid()) {
            return false;
        }
        if (expectedGeneration > 0 && expectedGeneration != generation.get()) {
            return false;
        }

        final Handler h = ensureGlHandler();
        if (h == null) {
            return false;
        }
        if (isOnGlThread()) {
            return bindExternalSurfaceOnGlThread(extSurface, surfaceGen, expectedGeneration);
        }

        final boolean[] ok = new boolean[1];
        final CountDownLatch latch = new CountDownLatch(1);
        boolean posted = h.post(new Runnable() {
            @Override
            public void run() {
                try {
                    ok[0] = bindExternalSurfaceOnGlThread(extSurface, surfaceGen, expectedGeneration);
                } finally {
                    latch.countDown();
                }
            }
        });
        if (!posted) {
            return false;
        }
        try {
            if (!latch.await(SURFACE_SYNC_TIMEOUT_MS, TimeUnit.MILLISECONDS)) {
                Diag.w("live-player", "setExternalSurface timed out surfGen=" + surfaceGen);
                return false;
            }
        } catch (InterruptedException ignored) {
            Thread.currentThread().interrupt();
            return false;
        }
        return ok[0];
    }

    /**
     * Synchronously unbinds the external Android Surface from MediaPlayer on the MediaPlayer/GL thread
     * BEFORE the OpenXR Composition Layer / swapchain is disabled or destroyed.
     * Never calls release() on the external Surface.
     */
    public void clearExternalSurfaceSync(final int expectedSurfaceGen, final boolean restoreInternalSurface) {
        final Handler h = getGlHandler();
        if (h == null) {
            synchronized (slotLock) {
                if (expectedSurfaceGen <= 0 || directSurfaceGen == expectedSurfaceGen) {
                    boolean had = directSurfaceActive;
                    directSurfaceActive = false;
                    directFirstFrame = false;
                    directSurfaceGen = 0;
                    directBoundMediaGen = 0;
                    if (had) directUnbindCount.incrementAndGet();
                    syncStateBufferLocked();
                }
            }
            return;
        }
        if (isOnGlThread()) {
            clearExternalSurfaceOnGlThread(expectedSurfaceGen, restoreInternalSurface);
            return;
        }

        final CountDownLatch latch = new CountDownLatch(1);
        boolean posted = h.post(new Runnable() {
            @Override
            public void run() {
                try {
                    clearExternalSurfaceOnGlThread(expectedSurfaceGen, restoreInternalSurface);
                } finally {
                    latch.countDown();
                }
            }
        });
        if (posted) {
            try {
                if (!latch.await(SURFACE_SYNC_TIMEOUT_MS, TimeUnit.MILLISECONDS)) {
                    Diag.w("live-player", "clearExternalSurfaceSync timed out surfGen=" + expectedSurfaceGen);
                }
            } catch (InterruptedException ignored) {
                Thread.currentThread().interrupt();
            }
        }
    }

    public boolean isDirectSurfaceActive() {
        return directSurfaceActive;
    }

    public boolean hasDirectFirstFrame() {
        return directFirstFrame;
    }

    public int getDirectSurfaceGeneration() {
        return directSurfaceGen;
    }

    public long getReadbackFrameCount() {
        return readbackFrameCount.get();
    }

    public int getDirectBindCount() {
        return directBindCount.get();
    }

    public int getDirectUnbindCount() {
        return directUnbindCount.get();
    }

    public int getGeneration() {
        return generation.get();
    }

    public ByteBuffer getStateBuffer() {
        return stateBuffer;
    }

    public int acquireLatestFrameSlot(int lastSeenSeq) {
        synchronized (slotLock) {
            if (released || directSurfaceActive || readySlot < 0 || readyGen != generation.get() || readySeq <= lastSeenSeq) {
                return -1;
            }
            ByteBuffer buf = slotBuffers[readySlot];
            if (buf == null || readyByteCount <= 0 || buf.capacity() < readyByteCount) {
                return -1;
            }
            pinnedSlot = readySlot;
            stateBuffer.putInt(STATE_PINNED_SEQ * 4, readySeq);
            stateBuffer.putInt(STATE_PINNED_WIDTH * 4, readyFrameWidth);
            stateBuffer.putInt(STATE_PINNED_HEIGHT * 4, readyFrameHeight);
            stateBuffer.putInt(STATE_PINNED_BYTES * 4, readyByteCount);
            return pinnedSlot;
        }
    }

    public ByteBuffer getFrameSlotBuffer(int slot) {
        synchronized (slotLock) {
            if (slot < 0 || slot >= SLOT_COUNT) return null;
            return slotBuffers[slot];
        }
    }

    public void releaseFrameSlot(int slot) {
        synchronized (slotLock) {
            if (pinnedSlot == slot) {
                pinnedSlot = -1;
            }
        }
    }

    public boolean isPrepared() {
        return prepared;
    }

    public boolean isPlaying() {
        return playing;
    }

    public boolean isEnded() {
        return ended;
    }

    public String getErrorMessage() {
        String msg = errorMessage;
        return msg == null ? "" : msg;
    }

    public int getVideoWidth() {
        return videoWidth;
    }

    public int getVideoHeight() {
        return videoHeight;
    }

    public int getFrameWidth() {
        synchronized (slotLock) {
            if (readyFrameWidth > 0) return readyFrameWidth;
        }
        return targetFrameWidth;
    }

    public int getFrameHeight() {
        synchronized (slotLock) {
            if (readyFrameHeight > 0) return readyFrameHeight;
        }
        return targetFrameHeight;
    }

    public int getFrameSeq() {
        return frameSeq.get();
    }

    public byte[] copyLatestFrameRgba() {
        synchronized (slotLock) {
            if (released || readySlot < 0 || readyGen != generation.get()
                    || readyFrameWidth <= 0 || readyFrameHeight <= 0 || readyByteCount <= 0) {
                return null;
            }
            ByteBuffer buf = slotBuffers[readySlot];
            if (buf == null || buf.capacity() < readyByteCount) {
                return null;
            }
            ByteBuffer dup = buf.duplicate();
            dup.position(0);
            dup.limit(readyByteCount);
            byte[] out = new byte[readyByteCount];
            dup.get(out, 0, readyByteCount);
            return out;
        }
    }

    static int[] computeFrameDimensions(int srcW, int srcH) {
        return computeFrameDimensions(srcW, srcH, MAX_FRAME_DIM);
    }

    static int[] computeFrameDimensions(int srcW, int srcH, int maxAllowedDim) {
        if (srcW <= 0 || srcH <= 0 || maxAllowedDim < 2) {
            return new int[]{0, 0};
        }
        int maxDim = Math.max(srcW, srcH);
        int fw = srcW;
        int fh = srcH;
        if (maxDim > maxAllowedDim) {
            double scale = (double) maxAllowedDim / (double) maxDim;
            fw = (int) Math.round(srcW * scale);
            fh = (int) Math.round(srcH * scale);
        }
        fw = Math.max(2, Math.min(maxAllowedDim, fw & ~1));
        fh = Math.max(2, Math.min(maxAllowedDim, fh & ~1));
        return new int[]{fw, fh};
    }

    static long frameIntervalNsFor(int frameW, int frameH) {
        return Math.max(frameW, frameH) > HIGH_FPS_MAX_DIM
                ? ULTRA_HD_FRAME_INTERVAL_NS
                : MIN_FRAME_INTERVAL_NS;
    }

    private Handler ensureGlHandler() {
        synchronized (threadLock) {
            if (released) return null;
            if (glHandler != null && glThread != null && glThread.isAlive()) {
                return glHandler;
            }
            glThread = new HandlerThread("PhotonVR-LiveGL");
            glThread.start();
            glHandler = new Handler(glThread.getLooper());
            return glHandler;
        }
    }

    private Handler getGlHandler() {
        synchronized (threadLock) {
            return glHandler;
        }
    }

    private boolean isOnGlThread() {
        synchronized (threadLock) {
            return glThread != null && Thread.currentThread() == glThread;
        }
    }

    private void syncStateBufferLocked() {
        int flags = 0;
        if (prepared) flags |= FLAG_PREPARED;
        if (playing) flags |= FLAG_PLAYING;
        if (ended) flags |= FLAG_ENDED;
        String err = errorMessage;
        if (err != null && !err.isEmpty()) flags |= FLAG_HAS_ERROR;
        if (directSurfaceActive) flags |= FLAG_DIRECT_SURFACE_ACTIVE;
        if (directFirstFrame) flags |= FLAG_DIRECT_FIRST_FRAME;
        stateBuffer.putInt(STATE_FLAGS * 4, flags);
        stateBuffer.putInt(STATE_FRAME_WIDTH * 4, readyFrameWidth > 0 ? readyFrameWidth : targetFrameWidth);
        stateBuffer.putInt(STATE_FRAME_HEIGHT * 4, readyFrameHeight > 0 ? readyFrameHeight : targetFrameHeight);
        stateBuffer.putInt(STATE_VIDEO_WIDTH * 4, videoWidth);
        stateBuffer.putInt(STATE_VIDEO_HEIGHT * 4, videoHeight);
        stateBuffer.putInt(STATE_GENERATION * 4, generation.get());
        stateBuffer.putInt(STATE_SLOT_EPOCH * 4, slotBufferEpoch);
    }

    private long fpsStartNs, fpsStartCount, outputFrames;

    static int measuredMilliFps(long frames, long elapsedNs) {
        if (elapsedNs <= 0 || frames <= 0) return 0;
        double fps = frames * 1.0e9 / elapsedNs;
        return fps <= 240 ? (int) Math.round(fps * 1000.0) : 0;
    }

    private void sampleFpsLocked(long count, long now) {
        long elapsed = now - fpsStartNs;
        if (fpsStartNs == 0 || count < fpsStartCount || elapsed > 4000000000L) {
            stateBuffer.putInt(STATE_MILLI_FPS * 4, 0);
        } else if (elapsed >= 2000000000L) {
            stateBuffer.putInt(STATE_MILLI_FPS * 4, measuredMilliFps(count - fpsStartCount, elapsed));
        } else return;
        fpsStartNs = now;
        fpsStartCount = count;
    }

    // Direct Surface bypasses SurfaceTexture. Poll the decoder counters on the player thread
    // twice per four seconds, without a Unity JNI call, readback or extra video sink.
    private final Runnable directFpsPoll = new Runnable() {
        @Override public void run() {
            int gen = activeMediaGen;
            if (released || !directSurfaceActive || !directFirstFrame || gen != generation.get() || mediaPlayer == null) return;
            long frames = -1;
            try {
                android.os.PersistableBundle stats = mediaPlayer.getMetrics();
                if (stats != null) {
                    frames = stats.getInt(MediaPlayer.MetricsConstants.FRAMES, -1)
                            - stats.getInt(MediaPlayer.MetricsConstants.FRAMES_DROPPED, 0);
                }
            } catch (RuntimeException ignored) { /* vendor counters may be unavailable */ }
            synchronized (slotLock) {
                if (released || !directSurfaceActive || gen != generation.get()) return;
                if (playing && frames >= 0) sampleFpsLocked(frames, SystemClock.elapsedRealtimeNanos());
                else {
                    fpsStartNs = 0;
                    stateBuffer.putInt(STATE_MILLI_FPS * 4, 0);
                }
            }
            Handler handler = getGlHandler();
            if (handler != null) handler.postDelayed(this, 2000);
        }
    };

    private void clearReadyFrameLocked() {
        fpsStartNs = fpsStartCount = outputFrames = 0;
        stateBuffer.putInt(STATE_MILLI_FPS * 4, 0);
        readySlot = -1;
        readySeq = 0;
        readyGen = 0;
        readyFrameWidth = 0;
        readyFrameHeight = 0;
        readyByteCount = 0;
        stateBuffer.putInt(STATE_FRAME_SEQ * 4, 0);
        syncStateBufferLocked();
    }

    /**
     * Picks a non-ready, non-pinned slot (guaranteed available with 3 slots) and ensures its direct ByteBuffer
     * has at least minBytes capacity. Never holds slotLock during buffer allocation or GL operations.
     */
    int acquireWriteSlot(int minBytes) {
        int writeSlot = 0;
        ByteBuffer existing;
        synchronized (slotLock) {
            for (int i = 0; i < SLOT_COUNT; i++) {
                if (i != readySlot && i != pinnedSlot) {
                    writeSlot = i;
                    break;
                }
            }
            existing = slotBuffers[writeSlot];
        }
        if (existing == null || existing.capacity() < minBytes) {
            ByteBuffer allocated = ByteBuffer.allocateDirect(minBytes).order(ByteOrder.nativeOrder());
            synchronized (slotLock) {
                slotBuffers[writeSlot] = allocated;
                slotBufferEpoch++;
                stateBuffer.putInt(STATE_SLOT_EPOCH * 4, slotBufferEpoch);
            }
        }
        return writeSlot;
    }

    /**
     * Publishes a completed write slot as the latest ready frame and advances monotonic frameSeq.
     */
    int publishFrameSlot(int slot, int gen, int fw, int fh, int byteCount) {
        synchronized (slotLock) {
            if (released || directSurfaceActive || gen != generation.get()) {
                return 0;
            }
            int seq = frameSeq.incrementAndGet();
            readySlot = slot;
            readySeq = seq;
            readyGen = gen;
            readyFrameWidth = fw;
            readyFrameHeight = fh;
            readyByteCount = byteCount;
            syncStateBufferLocked();
            stateBuffer.putInt(STATE_FRAME_SEQ * 4, seq);
            return seq;
        }
    }

    boolean bindExternalSurfaceOnGlThread(Surface extSurface, int surfaceGen, int expectedGeneration) {
        if (released || extSurface == null || surfaceGen <= 0 || !extSurface.isValid()) {
            return false;
        }
        int curGen = generation.get();
        if (expectedGeneration > 0 && expectedGeneration != curGen) {
            return false;
        }

        Handler h = getGlHandler();
        if (h != null) h.removeCallbacks(deferredRenderRunnable);
        pendingFrameRender = false;
        pboHasPending = false;
        pboPendingGen = 0;

        if (mediaPlayer != null && activeMediaGen == curGen) {
            try {
                mediaPlayer.setSurface(extSurface);
            } catch (Exception e) {
                Diag.w("live-player", "directSurface setSurface failed gen=" + curGen + " " + safeMsg(e));
                try {
                    if (surface != null) mediaPlayer.setSurface(surface);
                } catch (Exception ignored) {
                }
                return false;
            }
        }

        externalSurface = extSurface;
        externalSurfaceGen = surfaceGen;

        // If the current generation already rendered frames (e.g. hot-swapping mid-stream or surface recreation),
        // Android MediaPlayer does not re-emit MEDIA_INFO_VIDEO_RENDERING_START.
        boolean alreadyRendered = mediaPlayer != null
                && activeMediaGen == curGen
                && prepared
                && (firstFrameLogged || directFirstFrameLogged);
        if (alreadyRendered) {
            directFirstFrameLogged = true;
        } else {
            directFirstFrameLogged = false;
        }

        synchronized (slotLock) {
            if (released || (expectedGeneration > 0 && expectedGeneration != generation.get())) {
                if (mediaPlayer != null && surface != null) {
                    try { mediaPlayer.setSurface(surface); } catch (Exception ignored) {}
                }
                externalSurface = null;
                externalSurfaceGen = 0;
                directFirstFrameLogged = false;
                return false;
            }
            directSurfaceActive = true;
            directFirstFrame = alreadyRendered;
            directSurfaceGen = surfaceGen;
            directBoundMediaGen = curGen;
            directBindCount.incrementAndGet();
            clearReadyFrameLocked();
        }
        Diag.i("live-player", "directSurface bound gen=" + curGen + " surfGen=" + surfaceGen
                + " alreadyRendered=" + alreadyRendered);
        return true;
    }

    void clearExternalSurfaceOnGlThread(int expectedSurfaceGen, boolean restoreInternalSurface) {
        if (expectedSurfaceGen > 0 && externalSurfaceGen != 0 && externalSurfaceGen != expectedSurfaceGen) {
            return;
        }
        boolean hadExternal = (externalSurface != null) || directSurfaceActive;
        // Never release externalSurface; it is owned by the OpenXR swapchain.
        externalSurface = null;
        externalSurfaceGen = 0;
        directFirstFrameLogged = false;
        lastReadbackNs = 0L;
        pboHasPending = false;
        pboPendingGen = 0;

        if (mediaPlayer != null) {
            if (restoreInternalSurface && !released && ensureGlResourcesOnGlThread() && surface != null) {
                try {
                    mediaPlayer.setSurface(surface);
                } catch (Exception e) {
                    Diag.w("live-player", "restore internal surface failed: " + safeMsg(e));
                }
            } else {
                try {
                    mediaPlayer.setSurface(null);
                } catch (Exception ignored) {
                }
            }
        }

        synchronized (slotLock) {
            directSurfaceActive = false;
            directFirstFrame = false;
            directSurfaceGen = 0;
            directBoundMediaGen = 0;
            if (hadExternal) {
                directUnbindCount.incrementAndGet();
            }
            syncStateBufferLocked();
        }
        if (hadExternal) {
            Diag.i("live-player", "directSurface unbound surfGen=" + expectedSurfaceGen
                    + " restoreInternal=" + restoreInternalSurface);
        }
    }

    void onDirectRenderingStartOnGlThread(int gen) {
        if (released || gen != generation.get()) {
            return;
        }
        if (externalSurface == null || !directSurfaceActive) {
            return;
        }
        directFirstFrameLogged = true;
        synchronized (slotLock) {
            if (released || gen != generation.get() || !directSurfaceActive) {
                return;
            }
            directFirstFrame = true;
            syncStateBufferLocked();
        }
        Handler metricsHandler = getGlHandler();
        if (metricsHandler != null) {
            metricsHandler.removeCallbacks(directFpsPoll);
            metricsHandler.post(directFpsPoll);
        }
        Diag.i("live-player", "directFirstFrame gen=" + gen + " surfGen=" + externalSurfaceGen
                + " video=" + videoWidth + "x" + videoHeight);
    }

    private void prepareOnGlThread(final int gen, final String url) {
        if (released || gen != generation.get()) return;

        Handler h = getGlHandler();
        if (h != null) h.removeCallbacks(deferredRenderRunnable);
        pendingFrameRender = false;
        firstFrameLogged = false;
        directFirstFrameLogged = false;
        lastReadbackNs = 0L;

        releaseMediaPlayerOnGlThread();

        boolean useDirectSurface = externalSurface != null && externalSurface.isValid();
        Surface targetSurface;
        if (useDirectSurface) {
            targetSurface = externalSurface;
            synchronized (slotLock) {
                if (released || gen != generation.get()) return;
                directSurfaceActive = true;
                directFirstFrame = false;
                directBoundMediaGen = gen;
                syncStateBufferLocked();
            }
        } else {
            if (externalSurface != null || directSurfaceActive) {
                externalSurface = null;
                externalSurfaceGen = 0;
                synchronized (slotLock) {
                    if (!released) {
                        directSurfaceActive = false;
                        directFirstFrame = false;
                        directSurfaceGen = 0;
                        directBoundMediaGen = 0;
                        syncStateBufferLocked();
                    }
                }
            }
            if (!ensureGlResourcesOnGlThread()) {
                handleRuntimeErrorOnGlThread(gen, "Failed to initialize EGL/GLES live surface");
                return;
            }
            targetSurface = surface;
        }

        Diag.i("live-player", "prepare gen=" + gen + " direct=" + useDirectSurface + " host=" + Diag.host(url));

        MediaPlayer mp = new MediaPlayer();
        mediaPlayer = mp;
        activeMediaGen = gen;

        try {
            AudioAttributes attrs = new AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_MOVIE)
                    .build();
            mp.setAudioAttributes(attrs);
            mp.setSurface(targetSurface);
            mp.setVolume(volume, volume);

            mp.setOnInfoListener(new MediaPlayer.OnInfoListener() {
                @Override
                public boolean onInfo(MediaPlayer player, int what, int extra) {
                    if (released || gen != generation.get() || player != mediaPlayer) return false;
                    if (what == MediaPlayer.MEDIA_INFO_VIDEO_RENDERING_START) {
                        onDirectRenderingStartOnGlThread(gen);
                    }
                    return false;
                }
            });

            mp.setOnVideoSizeChangedListener(new MediaPlayer.OnVideoSizeChangedListener() {
                @Override
                public void onVideoSizeChanged(MediaPlayer player, int width, int height) {
                    if (released || gen != generation.get() || player != mediaPlayer) return;
                    if (width > 0 && height > 0) {
                        updateVideoSizeOnGlThread(gen, width, height);
                    }
                }
            });

            mp.setOnPreparedListener(new MediaPlayer.OnPreparedListener() {
                @Override
                public void onPrepared(MediaPlayer player) {
                    if (released || gen != generation.get() || player != mediaPlayer) return;
                    int vw = player.getVideoWidth();
                    int vh = player.getVideoHeight();
                    if (vw > 0 && vh > 0) {
                        updateVideoSizeOnGlThread(gen, vw, vh);
                    }
                    synchronized (slotLock) {
                        if (released || gen != generation.get()) return;
                        prepared = true;
                        syncStateBufferLocked();
                    }
                    Diag.i("live-player", "prepared gen=" + gen + " size=" + videoWidth + "x" + videoHeight);
                    if (!userPaused) {
                        try {
                            if (released || gen != generation.get() || player != mediaPlayer) return;
                            player.setVolume(volume, volume);
                            if (userPaused || gen != generation.get()) return;
                            player.start();
                            synchronized (slotLock) {
                                if (released || gen != generation.get()) return;
                                playing = true;
                                syncStateBufferLocked();
                            }
                        } catch (Exception e) {
                            handleRuntimeErrorOnGlThread(gen, "start failed: " + safeMsg(e));
                        }
                    }
                }
            });

            mp.setOnCompletionListener(new MediaPlayer.OnCompletionListener() {
                @Override
                public void onCompletion(MediaPlayer player) {
                    if (released || gen != generation.get() || player != mediaPlayer) return;
                    synchronized (slotLock) {
                        if (released || gen != generation.get()) return;
                        playing = false;
                        ended = true;
                        syncStateBufferLocked();
                    }
                    Diag.i("live-player", "completion gen=" + gen);
                }
            });

            mp.setOnErrorListener(new MediaPlayer.OnErrorListener() {
                @Override
                public boolean onError(MediaPlayer player, int what, int extra) {
                    if (released || gen != generation.get() || player != mediaPlayer) return true;
                    Diag.w("live-player", "error gen=" + gen + " what=" + what + " extra=" + extra);
                    handleRuntimeErrorOnGlThread(gen, "直播播放失败 (MediaPlayer " + what + "/" + extra + ")");
                    return true;
                }
            });

            mp.setDataSource(url);
            mp.prepareAsync();
        } catch (Exception e) {
            Diag.w("live-player", "prepare exception gen=" + gen + " " + safeMsg(e));
            handleRuntimeErrorOnGlThread(gen, "直播初始化失败: " + safeMsg(e));
        }
    }

    private void handleRuntimeErrorOnGlThread(int gen, String msg) {
        synchronized (slotLock) {
            if (released || gen != generation.get()) return;
            prepared = false;
            playing = false;
            errorMessage = msg == null || msg.isEmpty() ? "直播播放失败" : msg;
            syncStateBufferLocked();
        }
        releaseMediaPlayerOnGlThread();
    }

    private void releaseMediaPlayerOnGlThread() {
        final MediaPlayer mp = mediaPlayer;
        mediaPlayer = null;
        activeMediaGen = 0;
        pboHasPending = false;
        pboPendingGen = 0;
        if (mp != null) {
            try { mp.setOnPreparedListener(null); } catch (Exception ignored) {}
            try { mp.setOnVideoSizeChangedListener(null); } catch (Exception ignored) {}
            try { mp.setOnInfoListener(null); } catch (Exception ignored) {}
            try { mp.setOnCompletionListener(null); } catch (Exception ignored) {}
            try { mp.setOnErrorListener(null); } catch (Exception ignored) {}
            try { mp.setSurface(null); } catch (Exception ignored) {}
            try {
                TEARDOWN_EXECUTOR.execute(new Runnable() {
                    @Override
                    public void run() {
                        try { mp.reset(); } catch (Exception ignored) {}
                        try { mp.release(); } catch (Exception ignored) {}
                    }
                });
            } catch (Exception ignored) {
                try { mp.reset(); } catch (Exception ignored2) {}
                try { mp.release(); } catch (Exception ignored2) {}
            }
        }
    }

    private void updateVideoSizeOnGlThread(int gen, int vw, int vh) {
        int[] dims = computeFrameDimensions(vw, vh);
        synchronized (slotLock) {
            if (released || gen != generation.get()) return;
            videoWidth = vw;
            videoHeight = vh;
            targetFrameWidth = dims[0];
            targetFrameHeight = dims[1];
            syncStateBufferLocked();
        }
        if (!directSurfaceActive && dims[0] > 0 && dims[1] > 0) {
            ensureFboOnGlThread(gen, dims[0], dims[1]);
        }
    }

    private boolean ensureGlResourcesOnGlThread() {
        if (eglContext != EGL14.EGL_NO_CONTEXT && surfaceTexture != null && surface != null && glProgram != 0) {
            return EGL14.eglMakeCurrent(eglDisplay, eglSurface, eglSurface, eglContext);
        }

        releaseGlResourcesOnGlThread();

        eglDisplay = EGL14.eglGetDisplay(EGL14.EGL_DEFAULT_DISPLAY);
        if (eglDisplay == EGL14.EGL_NO_DISPLAY) {
            return false;
        }
        int[] version = new int[2];
        if (!EGL14.eglInitialize(eglDisplay, version, 0, version, 1)) {
            eglDisplay = EGL14.EGL_NO_DISPLAY;
            return false;
        }

        int[] configAttribs = {
                EGL14.EGL_RED_SIZE, 8,
                EGL14.EGL_GREEN_SIZE, 8,
                EGL14.EGL_BLUE_SIZE, 8,
                EGL14.EGL_ALPHA_SIZE, 8,
                EGL14.EGL_RENDERABLE_TYPE, EGL14.EGL_OPENGL_ES2_BIT,
                EGL14.EGL_SURFACE_TYPE, EGL14.EGL_PBUFFER_BIT,
                EGL14.EGL_NONE
        };
        EGLConfig[] configs = new EGLConfig[1];
        int[] numConfigs = new int[1];
        if (!EGL14.eglChooseConfig(eglDisplay, configAttribs, 0, configs, 0, 1, numConfigs, 0)
                || numConfigs[0] <= 0 || configs[0] == null) {
            releaseGlResourcesOnGlThread();
            return false;
        }

        // Prefer OpenGL ES 3.0 for async dual-PBO readback; fall back cleanly to ES 2.0.
        int[] ctxAttribs3 = {
                EGL14.EGL_CONTEXT_CLIENT_VERSION, 3,
                EGL14.EGL_NONE
        };
        eglContext = EGL14.eglCreateContext(eglDisplay, configs[0], EGL14.EGL_NO_CONTEXT, ctxAttribs3, 0);
        if (eglContext != EGL14.EGL_NO_CONTEXT) {
            useGles3 = true;
        } else {
            useGles3 = false;
            int[] ctxAttribs2 = {
                    EGL14.EGL_CONTEXT_CLIENT_VERSION, 2,
                    EGL14.EGL_NONE
            };
            eglContext = EGL14.eglCreateContext(eglDisplay, configs[0], EGL14.EGL_NO_CONTEXT, ctxAttribs2, 0);
        }
        if (eglContext == EGL14.EGL_NO_CONTEXT) {
            releaseGlResourcesOnGlThread();
            return false;
        }

        int[] surfAttribs = {
                EGL14.EGL_WIDTH, 1,
                EGL14.EGL_HEIGHT, 1,
                EGL14.EGL_NONE
        };
        eglSurface = EGL14.eglCreatePbufferSurface(eglDisplay, configs[0], surfAttribs, 0);
        if (eglSurface == EGL14.EGL_NO_SURFACE) {
            releaseGlResourcesOnGlThread();
            return false;
        }

        if (!EGL14.eglMakeCurrent(eglDisplay, eglSurface, eglSurface, eglContext)) {
            releaseGlResourcesOnGlThread();
            return false;
        }

        Diag.i("live-player", "EGL initialized gles=" + (useGles3 ? 3 : 2));

        glProgram = buildProgram(VERTEX_SHADER, FRAGMENT_SHADER);
        if (glProgram == 0) {
            releaseGlResourcesOnGlThread();
            return false;
        }
        aPosLoc = GLES20.glGetAttribLocation(glProgram, "aPos");
        aTexCoordLoc = GLES20.glGetAttribLocation(glProgram, "aTexCoord");
        uTexMatrixLoc = GLES20.glGetUniformLocation(glProgram, "uTexMatrix");
        sTextureLoc = GLES20.glGetUniformLocation(glProgram, "sTexture");

        quadBuffer = ByteBuffer.allocateDirect(QUAD_COORDS.length * 4)
                .order(ByteOrder.nativeOrder())
                .asFloatBuffer();
        quadBuffer.put(QUAD_COORDS);
        quadBuffer.position(0);

        int[] tex = new int[1];
        GLES20.glGenTextures(1, tex, 0);
        oesTexId = tex[0];
        GLES20.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, oesTexId);
        GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_MIN_FILTER, GLES20.GL_LINEAR);
        GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_MAG_FILTER, GLES20.GL_LINEAR);
        GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_WRAP_S, GLES20.GL_CLAMP_TO_EDGE);
        GLES20.glTexParameteri(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, GLES20.GL_TEXTURE_WRAP_T, GLES20.GL_CLAMP_TO_EDGE);
        GLES20.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, 0);

        surfaceTexture = new SurfaceTexture(oesTexId);
        Handler h = getGlHandler();
        surfaceTexture.setOnFrameAvailableListener(new SurfaceTexture.OnFrameAvailableListener() {
            @Override
            public void onFrameAvailable(SurfaceTexture st) {
                onSurfaceFrameAvailableOnGlThread(st);
            }
        }, h);
        surface = new Surface(surfaceTexture);
        return true;
    }

    private void onSurfaceFrameAvailableOnGlThread(SurfaceTexture st) {
        if (released || st != surfaceTexture) return;
        try {
            if (eglDisplay != EGL14.EGL_NO_DISPLAY && eglContext != EGL14.EGL_NO_CONTEXT) {
                EGL14.eglMakeCurrent(eglDisplay, eglSurface, eglSurface, eglContext);
            }
            st.updateTexImage();
        } catch (Exception ignored) {
            return;
        }

        if (directSurfaceActive || !prepared || activeMediaGen != generation.get() || mediaPlayer == null) {
            return;
        }

        // Measure decoder output before the FBO/readback pacing limit.
        synchronized (slotLock) {
            if (activeMediaGen == generation.get() && !directSurfaceActive)
                sampleFpsLocked(++outputFrames, SystemClock.elapsedRealtimeNanos());
        }
        long frameIntervalNs = frameIntervalNsFor(
                fboWidth > 0 ? fboWidth : targetFrameWidth,
                fboHeight > 0 ? fboHeight : targetFrameHeight);
        long nowNs = SystemClock.elapsedRealtimeNanos();
        if (firstFrameLogged && (nowNs - lastReadbackNs) < frameIntervalNs) {
            if (!pendingFrameRender) {
                Handler h = getGlHandler();
                if (h != null) {
                    long delayMs = Math.max(1L, (frameIntervalNs - (nowNs - lastReadbackNs) + 999_999L) / 1_000_000L);
                    pendingFrameRender = true;
                    h.postDelayed(deferredRenderRunnable, delayMs);
                }
            }
            return;
        }

        if (pendingFrameRender) {
            Handler h = getGlHandler();
            if (h != null) h.removeCallbacks(deferredRenderRunnable);
            pendingFrameRender = false;
        }
        renderCurrentSurfaceTextureOnGlThread(false);
    }

    private void renderCurrentSurfaceTextureOnGlThread(boolean fromDeferred) {
        if (released || directSurfaceActive || !prepared || activeMediaGen != generation.get() || mediaPlayer == null || surfaceTexture == null) {
            return;
        }

        int vw = videoWidth;
        int vh = videoHeight;
        if (vw <= 0 || vh <= 0) {
            try {
                vw = mediaPlayer.getVideoWidth();
                vh = mediaPlayer.getVideoHeight();
            } catch (Exception ignored) {
                return;
            }
            if (vw > 0 && vh > 0) {
                updateVideoSizeOnGlThread(activeMediaGen, vw, vh);
            } else {
                return;
            }
        }

        int fw = targetFrameWidth;
        int fh = targetFrameHeight;
        if (fw <= 0 || fh <= 0) return;

        if (!ensureFboOnGlThread(activeMediaGen, fw, fh)) return;
        fw = fboWidth;
        fh = fboHeight;

        surfaceTexture.getTransformMatrix(stMatrix);

        GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, fboId);
        GLES20.glViewport(0, 0, fw, fh);
        GLES20.glUseProgram(glProgram);

        GLES20.glActiveTexture(GLES20.GL_TEXTURE0);
        GLES20.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, oesTexId);
        GLES20.glUniform1i(sTextureLoc, 0);
        GLES20.glUniformMatrix4fv(uTexMatrixLoc, 1, false, stMatrix, 0);

        quadBuffer.position(0);
        GLES20.glEnableVertexAttribArray(aPosLoc);
        GLES20.glVertexAttribPointer(aPosLoc, 2, GLES20.GL_FLOAT, false, 16, quadBuffer);

        quadBuffer.position(2);
        GLES20.glEnableVertexAttribArray(aTexCoordLoc);
        GLES20.glVertexAttribPointer(aTexCoordLoc, 2, GLES20.GL_FLOAT, false, 16, quadBuffer);

        GLES20.glDrawArrays(GLES20.GL_TRIANGLE_STRIP, 0, 4);

        GLES20.glDisableVertexAttribArray(aPosLoc);
        GLES20.glDisableVertexAttribArray(aTexCoordLoc);
        GLES20.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, 0);

        int byteCount = fw * fh * 4;
        GLES20.glPixelStorei(GLES20.GL_PACK_ALIGNMENT, 4);

        // First frame of a generation uses immediate sync readback so firstFrame latency stays minimal;
        // subsequent frames pipeline asynchronously via dual GLES 3.0 PBOs (with ES 2.0 sync fallback).
        if (firstFrameLogged && useGles3 && ensurePboOnGlThread(byteCount)) {
            int writeIdx = pboWriteIndex;
            int readIdx = 1 - writeIdx;

            GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, pboIds[writeIdx]);
            GLES30.glReadPixels(0, 0, fw, fh, GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, 0);
            readbackFrameCount.incrementAndGet();

            if (pboHasPending && pboPendingGen == activeMediaGen) {
                int pendingBytes = pboPendingWidth * pboPendingHeight * 4;
                if (pendingBytes > 0 && pendingBytes <= pboSize) {
                    GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, pboIds[readIdx]);
                    Buffer mapped = GLES30.glMapBufferRange(
                            GLES30.GL_PIXEL_PACK_BUFFER, 0, pendingBytes, GLES30.GL_MAP_READ_BIT);
                    if (mapped instanceof ByteBuffer) {
                        ByteBuffer src = (ByteBuffer) mapped;
                        src.position(0);
                        src.limit(pendingBytes);
                        int writeSlot = acquireWriteSlot(pendingBytes);
                        ByteBuffer dst = slotBuffers[writeSlot];
                        dst.clear();
                        dst.limit(pendingBytes);
                        dst.put(src);
                        dst.position(0);
                        dst.limit(pendingBytes);
                        GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
                        if (activeMediaGen == generation.get()) {
                            publishFrameSlot(writeSlot, activeMediaGen, pboPendingWidth, pboPendingHeight, pendingBytes);
                        }
                    } else if (mapped != null) {
                        GLES30.glUnmapBuffer(GLES30.GL_PIXEL_PACK_BUFFER);
                    }
                }
            }

            GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
            GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, 0);

            pboHasPending = true;
            pboPendingGen = activeMediaGen;
            pboPendingWidth = fw;
            pboPendingHeight = fh;
            pboWriteIndex = readIdx;
            lastReadbackNs = SystemClock.elapsedRealtimeNanos();
            return;
        }

        if (useGles3) {
            GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
        }
        int writeSlot = acquireWriteSlot(byteCount);
        ByteBuffer dst = slotBuffers[writeSlot];
        dst.clear();
        dst.limit(byteCount);
        GLES20.glReadPixels(0, 0, fw, fh, GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, dst);
        readbackFrameCount.incrementAndGet();
        GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, 0);

        lastReadbackNs = SystemClock.elapsedRealtimeNanos();

        if (activeMediaGen != generation.get()) return;

        dst.position(0);
        dst.limit(byteCount);
        publishFrameSlot(writeSlot, activeMediaGen, fw, fh, byteCount);
        pboHasPending = false;
        pboPendingGen = 0;

        if (!firstFrameLogged) {
            firstFrameLogged = true;
            Diag.i("live-player", "firstFrame gen=" + activeMediaGen + " frame=" + fw + "x" + fh
                    + " video=" + vw + "x" + vh + " gles=" + (useGles3 ? 3 : 2)
                    + (fromDeferred ? " deferred" : ""));
        }
    }

    private boolean ensurePboOnGlThread(int byteCount) {
        if (!useGles3 || byteCount <= 0) return false;
        if (pboIds[0] != 0 && pboIds[1] != 0 && pboSize == byteCount) {
            return true;
        }
        releasePboOnGlThread();
        GLES30.glGenBuffers(2, pboIds, 0);
        if (pboIds[0] == 0 || pboIds[1] == 0) {
            releasePboOnGlThread();
            useGles3 = false;
            return false;
        }
        for (int i = 0; i < 2; i++) {
            GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, pboIds[i]);
            GLES30.glBufferData(GLES30.GL_PIXEL_PACK_BUFFER, byteCount, null, GLES30.GL_STREAM_READ);
        }
        GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
        pboSize = byteCount;
        pboWriteIndex = 0;
        pboHasPending = false;
        pboPendingGen = 0;
        pboPendingWidth = 0;
        pboPendingHeight = 0;
        return true;
    }

    private void releasePboOnGlThread() {
        if (pboIds[0] != 0 || pboIds[1] != 0) {
            if (useGles3) {
                try {
                    GLES30.glBindBuffer(GLES30.GL_PIXEL_PACK_BUFFER, 0);
                    GLES30.glDeleteBuffers(2, pboIds, 0);
                } catch (Exception ignored) {}
            }
            pboIds[0] = 0;
            pboIds[1] = 0;
        }
        pboSize = 0;
        pboWriteIndex = 0;
        pboHasPending = false;
        pboPendingGen = 0;
        pboPendingWidth = 0;
        pboPendingHeight = 0;
    }

    private boolean ensureFboOnGlThread(int gen, int w, int h) {
        if (fboId != 0 && fboTexId != 0 && fboWidth == w && fboHeight == h) {
            return true;
        }
        if (tryCreateFboOnGlThread(w, h)) {
            return true;
        }

        int maxDim = Math.max(w, h);
        if (maxDim > FALLBACK_FRAME_DIM_2K) {
            int[] fb2k = computeFrameDimensions(w, h, FALLBACK_FRAME_DIM_2K);
            if (fb2k[0] > 0 && fb2k[1] > 0 && tryCreateFboOnGlThread(fb2k[0], fb2k[1])) {
                Diag.w("live-player", "FBO fallback 2K: " + w + "x" + h + " -> " + fb2k[0] + "x" + fb2k[1]);
                synchronized (slotLock) {
                    if (!released && gen == generation.get()) {
                        targetFrameWidth = fb2k[0];
                        targetFrameHeight = fb2k[1];
                        syncStateBufferLocked();
                    }
                }
                return true;
            }
        }
        if (maxDim > FALLBACK_FRAME_DIM_1080) {
            int[] fb1080 = computeFrameDimensions(w, h, FALLBACK_FRAME_DIM_1080);
            if (fb1080[0] > 0 && fb1080[1] > 0 && tryCreateFboOnGlThread(fb1080[0], fb1080[1])) {
                Diag.w("live-player", "FBO fallback 1080p: " + w + "x" + h + " -> " + fb1080[0] + "x" + fb1080[1]);
                synchronized (slotLock) {
                    if (!released && gen == generation.get()) {
                        targetFrameWidth = fb1080[0];
                        targetFrameHeight = fb1080[1];
                        syncStateBufferLocked();
                    }
                }
                return true;
            }
        }
        return false;
    }

    private boolean tryCreateFboOnGlThread(int w, int h) {
        releaseFboOnGlThread();

        while (GLES20.glGetError() != GLES20.GL_NO_ERROR) {
            // Drain stale GL errors before FBO texture allocation.
        }

        int[] tex = new int[1];
        GLES20.glGenTextures(1, tex, 0);
        fboTexId = tex[0];
        if (fboTexId == 0) {
            releaseFboOnGlThread();
            return false;
        }
        GLES20.glBindTexture(GLES20.GL_TEXTURE_2D, fboTexId);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_MIN_FILTER, GLES20.GL_LINEAR);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_MAG_FILTER, GLES20.GL_LINEAR);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_WRAP_S, GLES20.GL_CLAMP_TO_EDGE);
        GLES20.glTexParameteri(GLES20.GL_TEXTURE_2D, GLES20.GL_TEXTURE_WRAP_T, GLES20.GL_CLAMP_TO_EDGE);
        GLES20.glTexImage2D(GLES20.GL_TEXTURE_2D, 0, GLES20.GL_RGBA, w, h, 0,
                GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, null);
        int texErr = GLES20.glGetError();
        GLES20.glBindTexture(GLES20.GL_TEXTURE_2D, 0);
        if (texErr != GLES20.GL_NO_ERROR) {
            Diag.w("live-player", "FBO tex alloc error=" + texErr + " size=" + w + "x" + h);
            releaseFboOnGlThread();
            return false;
        }

        int[] fbo = new int[1];
        GLES20.glGenFramebuffers(1, fbo, 0);
        fboId = fbo[0];
        if (fboId == 0) {
            releaseFboOnGlThread();
            return false;
        }
        GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, fboId);
        GLES20.glFramebufferTexture2D(GLES20.GL_FRAMEBUFFER, GLES20.GL_COLOR_ATTACHMENT0,
                GLES20.GL_TEXTURE_2D, fboTexId, 0);
        int status = GLES20.glCheckFramebufferStatus(GLES20.GL_FRAMEBUFFER);
        GLES20.glBindFramebuffer(GLES20.GL_FRAMEBUFFER, 0);

        if (status != GLES20.GL_FRAMEBUFFER_COMPLETE) {
            Diag.w("live-player", "FBO incomplete status=" + status + " size=" + w + "x" + h);
            releaseFboOnGlThread();
            return false;
        }
        fboWidth = w;
        fboHeight = h;
        return true;
    }

    private void releaseFboOnGlThread() {
        pboHasPending = false;
        pboPendingGen = 0;
        if (fboId != 0) {
            GLES20.glDeleteFramebuffers(1, new int[]{fboId}, 0);
            fboId = 0;
        }
        if (fboTexId != 0) {
            GLES20.glDeleteTextures(1, new int[]{fboTexId}, 0);
            fboTexId = 0;
        }
        fboWidth = 0;
        fboHeight = 0;
    }

    private void releaseGlResourcesOnGlThread() {
        if (surface != null) {
            try { surface.release(); } catch (Exception ignored) {}
            surface = null;
        }
        if (surfaceTexture != null) {
            try { surfaceTexture.setOnFrameAvailableListener(null); } catch (Exception ignored) {}
            try { surfaceTexture.release(); } catch (Exception ignored) {}
            surfaceTexture = null;
        }
        if (eglDisplay != EGL14.EGL_NO_DISPLAY && eglContext != EGL14.EGL_NO_CONTEXT) {
            try {
                EGL14.eglMakeCurrent(eglDisplay, eglSurface, eglSurface, eglContext);
                releasePboOnGlThread();
                releaseFboOnGlThread();
                if (oesTexId != 0) {
                    GLES20.glDeleteTextures(1, new int[]{oesTexId}, 0);
                    oesTexId = 0;
                }
                if (glProgram != 0) {
                    GLES20.glDeleteProgram(glProgram);
                    glProgram = 0;
                }
            } catch (Exception ignored) {
            }
            try {
                EGL14.eglMakeCurrent(eglDisplay, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_CONTEXT);
            } catch (Exception ignored) {
            }
        }
        if (eglSurface != EGL14.EGL_NO_SURFACE && eglDisplay != EGL14.EGL_NO_DISPLAY) {
            try { EGL14.eglDestroySurface(eglDisplay, eglSurface); } catch (Exception ignored) {}
            eglSurface = EGL14.EGL_NO_SURFACE;
        }
        if (eglContext != EGL14.EGL_NO_CONTEXT && eglDisplay != EGL14.EGL_NO_DISPLAY) {
            try { EGL14.eglDestroyContext(eglDisplay, eglContext); } catch (Exception ignored) {}
            eglContext = EGL14.EGL_NO_CONTEXT;
        }
        if (eglDisplay != EGL14.EGL_NO_DISPLAY) {
            try { EGL14.eglTerminate(eglDisplay); } catch (Exception ignored) {}
            eglDisplay = EGL14.EGL_NO_DISPLAY;
        }
        useGles3 = false;
    }

    private static int buildProgram(String vsSrc, String fsSrc) {
        int vs = compileShader(GLES20.GL_VERTEX_SHADER, vsSrc);
        if (vs == 0) return 0;
        int fs = compileShader(GLES20.GL_FRAGMENT_SHADER, fsSrc);
        if (fs == 0) {
            GLES20.glDeleteShader(vs);
            return 0;
        }
        int prog = GLES20.glCreateProgram();
        if (prog == 0) {
            GLES20.glDeleteShader(vs);
            GLES20.glDeleteShader(fs);
            return 0;
        }
        GLES20.glAttachShader(prog, vs);
        GLES20.glAttachShader(prog, fs);
        GLES20.glLinkProgram(prog);
        int[] linked = new int[1];
        GLES20.glGetProgramiv(prog, GLES20.GL_LINK_STATUS, linked, 0);
        GLES20.glDeleteShader(vs);
        GLES20.glDeleteShader(fs);
        if (linked[0] == 0) {
            Diag.w("live-player", "GL program link failed: " + GLES20.glGetProgramInfoLog(prog));
            GLES20.glDeleteProgram(prog);
            return 0;
        }
        return prog;
    }

    private static int compileShader(int type, String src) {
        int shader = GLES20.glCreateShader(type);
        if (shader == 0) return 0;
        GLES20.glShaderSource(shader, src);
        GLES20.glCompileShader(shader);
        int[] compiled = new int[1];
        GLES20.glGetShaderiv(shader, GLES20.GL_COMPILE_STATUS, compiled, 0);
        if (compiled[0] == 0) {
            Diag.w("live-player", "GL shader compile failed: " + GLES20.glGetShaderInfoLog(shader));
            GLES20.glDeleteShader(shader);
            return 0;
        }
        return shader;
    }

    private static String safeMsg(Throwable t) {
        String m = t == null ? null : t.getMessage();
        return (m == null || m.isEmpty()) ? (t == null ? "error" : t.getClass().getSimpleName()) : m;
    }
}
