package com.shootar.phantom;

import android.app.Activity;
import android.app.ActivityManager;
import android.content.Context;
import android.hardware.Sensor;
import android.hardware.SensorEvent;
import android.hardware.SensorEventListener;
import android.hardware.SensorManager;
import android.hardware.camera2.CameraAccessException;
import android.hardware.camera2.CameraCaptureSession;
import android.hardware.camera2.CameraCharacteristics;
import android.hardware.camera2.CameraDevice;
import android.hardware.camera2.CameraManager;
import android.hardware.camera2.CaptureRequest;
import android.os.Handler;
import android.os.HandlerThread;
import android.util.Size;
import android.view.Surface;
import android.media.Image;
import android.media.ImageReader;
import android.os.Build;
import android.os.PowerManager;

import java.nio.ByteBuffer;

/**
 * Android 7.0+ (API 24+) bridge feeding Camera2 YUV_420_888 direct buffers,
 * focal length, IMU deltas and thermal/memory tier to libphantom_vision.so.
 */
public final class PhantomVisionBridge implements SensorEventListener {
    private static boolean sNativeLoaded = false;

    static {
        try {
            System.loadLibrary("phantom_vision");
            sNativeLoaded = true;
        } catch (UnsatisfiedLinkError ignored) {
            sNativeLoaded = false;
        }
    }

    public static native void nativeInit(float refHeightM);
    public static native void nativeShutdown();
    public static native void nativeSetThermalTier(int tier, int lowMem);
    public static native void nativeSetTeamColors(float alphaHueDeg, float bravoHueDeg, float tolDeg);
    public static native void nativeSubmitImu(float yawDeltaDeg, float pitchDeltaDeg, long timestampNs);
    public static native void nativeSubmitImuRaw(float gx, float gy, float gz, float ax, float ay, float az,
                                                  float mx, float my, float mz, int hasMag, long timestampNs);
    public static native void nativeSubmitFrame(
        ByteBuffer yBuf, ByteBuffer uBuf, ByteBuffer vBuf,
        int width, int height, int yStride, int uvStride, int uvPixelStride,
        int rotationDeg, float focalPx, float refHeightM, long timestampNs);
    public static native int nativeGetOcclusionKind();
    public static native int nativeGetOcclusionSnapshot(float[] outFloats);

    private final Activity activity;
    private SensorManager sensorManager;
    private Sensor gyroSensor;
    private Sensor accelSensor;
    private Sensor magSensor;
    private final float[] lastAccel = new float[]{0f, 0f, 9.81f};
    private final float[] lastMag = new float[]{0f, 0f, 0f};
    private boolean hasMagSample = false;
    // Camera2 session (Idea 1)
    private HandlerThread camThread;
    private CameraDevice cameraDevice;
    private CameraCaptureSession captureSession;
    private ImageReader imageReader;
    private int frameRotationDeg = 0;
    private long lastGyroNs = 0L;
    private float focalPx = 500f;
    private float refHeightM = 1.72f;
    private long lastSubmitNs = 0L;
    private long minIntervalNs = 66_000_000L; // 15 Hz default

    public PhantomVisionBridge(Activity activity, float refHeightM) {
        this.activity = activity;
        this.refHeightM = refHeightM;
    }

    public static boolean isNativeLoaded() {
        return sNativeLoaded;
    }

    public void start() {
        if (!sNativeLoaded || activity == null) return;
        nativeInit(refHeightM);
        queryBackCameraFocalPx();
        updateThermalAndMemory();

        sensorManager = (SensorManager) activity.getSystemService(Context.SENSOR_SERVICE);
        if (sensorManager != null) {
            gyroSensor = sensorManager.getDefaultSensor(Sensor.TYPE_GYROSCOPE);
            if (gyroSensor != null) {
                sensorManager.registerListener(this, gyroSensor, SensorManager.SENSOR_DELAY_GAME);
            }
            accelSensor = sensorManager.getDefaultSensor(Sensor.TYPE_ACCELEROMETER);
            if (accelSensor != null) {
                sensorManager.registerListener(this, accelSensor, SensorManager.SENSOR_DELAY_GAME);
            }
            magSensor = sensorManager.getDefaultSensor(Sensor.TYPE_MAGNETIC_FIELD);
            if (magSensor != null) {
                sensorManager.registerListener(this, magSensor, SensorManager.SENSOR_DELAY_GAME);
            }
        }
    }

    /** Idea 1: full Camera2 pipeline — back camera -> ImageReader YUV_420_888 -> native (gralloc-backed direct buffers, zero-copy into the .so). */
    public void startCamera() {
        startCamera(640, 480);
    }

    public void startCamera(final int width, final int height) {
        if (!sNativeLoaded || activity == null) return;
        try {
            CameraManager cm = (CameraManager) activity.getSystemService(Context.CAMERA_SERVICE);
            if (cm == null) return;
            String backId = null;
            for (String id : cm.getCameraIdList()) {
                CameraCharacteristics cc = cm.getCameraCharacteristics(id);
                Integer facing = cc.get(CameraCharacteristics.LENS_FACING);
                if (facing != null && facing == CameraCharacteristics.LENS_FACING_BACK) { backId = id; break; }
            }
            if (backId == null) return;
            if (camThread == null) {
                camThread = new HandlerThread("phantom-vision-cam");
                camThread.start();
            }
            final Handler handler = new Handler(camThread.getLooper());
            imageReader = ImageReader.newInstance(width, height, android.graphics.ImageFormat.YUV_420_888, 3);
            imageReader.setOnImageAvailableListener(new ImageReader.OnImageAvailableListener() {
                @Override public void onImageAvailable(ImageReader reader) {
                    PhantomVisionBridge.this.onImageAvailable(reader, frameRotationDeg);
                }
            }, handler);
            cm.openCamera(backId, new CameraDevice.StateCallback() {
                @Override public void onOpened(final CameraDevice device) {
                    cameraDevice = device;
                    try {
                        CaptureRequest.Builder builder = device.createCaptureRequest(CameraDevice.TEMPLATE_PREVIEW);
                        builder.addTarget(imageReader.getSurface());
                        builder.set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_PICTURE);
                        final CaptureRequest request = builder.build();
                        device.createCaptureSession(java.util.Collections.singletonList(imageReader.getSurface()),
                                new CameraCaptureSession.StateCallback() {
                                    @Override public void onConfigured(CameraCaptureSession session) {
                                        captureSession = session;
                                        try {
                                            session.setRepeatingRequest(request, null, handler);
                                        } catch (CameraAccessException ignored) { }
                                    }
                                    @Override public void onConfigureFailed(CameraCaptureSession session) { }
                                }, handler);
                    } catch (CameraAccessException ignored) { }
                }
                @Override public void onDisconnected(CameraDevice device) { device.close(); }
                @Override public void onError(CameraDevice device, int error) { device.close(); }
            }, handler);
        } catch (Exception ignored) {
        }
    }

    public void stopCamera() {
        try {
            if (captureSession != null) { captureSession.close(); captureSession = null; }
            if (cameraDevice != null) { cameraDevice.close(); cameraDevice = null; }
            if (imageReader != null) { imageReader.close(); imageReader = null; }
            if (camThread != null) { camThread.quitSafely(); camThread = null; }
        } catch (Exception ignored) { }
    }

    /** Device rotation in degrees (0/90/180/270) for native frame metadata. */
    public void setFrameRotationDeg(int deg) { frameRotationDeg = deg; }

    public void stop() {
        stopCamera();
        if (sensorManager != null) {
            sensorManager.unregisterListener(this);
            sensorManager = null;
        }
        if (sNativeLoaded) nativeShutdown();
    }

    /** Zero-copy Camera2 ImageReader frame callback. */
    public void onImageAvailable(ImageReader reader, int rotationDeg) {
        if (!sNativeLoaded || reader == null) return;
        Image img = reader.acquireLatestImage();
        if (img == null) return;
        try {
            long ts = img.getTimestamp();
            if (lastSubmitNs > 0L && (ts - lastSubmitNs) < minIntervalNs) return;
            lastSubmitNs = ts;

            Image.Plane[] planes = img.getPlanes();
            if (planes == null || planes.length < 1) return;
            ByteBuffer yBuf = planes[0].getBuffer();
            ByteBuffer uBuf = planes.length > 1 ? planes[1].getBuffer() : null;
            ByteBuffer vBuf = planes.length > 2 ? planes[2].getBuffer() : null;
            int uvStride = planes.length > 1 ? planes[1].getRowStride() : 0;
            int uvPxStride = planes.length > 1 ? planes[1].getPixelStride() : 0;

            nativeSubmitFrame(
                yBuf, uBuf, vBuf,
                img.getWidth(), img.getHeight(),
                planes[0].getRowStride(), uvStride, uvPxStride,
                rotationDeg, focalPx, refHeightM, ts
            );
        } finally {
            img.close();
        }
    }

    /** Idea 10: poll thermal headroom (API 29+) and RAM pressure (API 24+). */
    public void updateThermalAndMemory() {
        if (!sNativeLoaded || activity == null) return;
        int tier = 0;
        int lowMem = 0;
        ActivityManager am = (ActivityManager) activity.getSystemService(Context.ACTIVITY_SERVICE);
        if (am != null) {
            ActivityManager.MemoryInfo mi = new ActivityManager.MemoryInfo();
            am.getMemoryInfo(mi);
            if (mi.lowMemory || mi.availMem < 350L * 1024L * 1024L) lowMem = 1;
        }
        if (Build.VERSION.SDK_INT >= 29) {
            PowerManager pm = (PowerManager) activity.getSystemService(Context.POWER_SERVICE);
            if (pm != null) {
                int status = pm.getCurrentThermalStatus();
                if (status >= PowerManager.THERMAL_STATUS_SEVERE) tier = 2;
                else if (status >= PowerManager.THERMAL_STATUS_MODERATE) tier = 1;
            }
        }
        nativeSetThermalTier(tier, lowMem);
        minIntervalNs = (lowMem == 1 || tier >= 2) ? 166_000_000L : (tier == 1 ? 100_000_000L : 66_000_000L);
    }

    private void queryBackCameraFocalPx() {
        try {
            CameraManager cm = (CameraManager) activity.getSystemService(Context.CAMERA_SERVICE);
            if (cm == null) return;
            for (String id : cm.getCameraIdList()) {
                CameraCharacteristics cc = cm.getCameraCharacteristics(id);
                Integer facing = cc.get(CameraCharacteristics.LENS_FACING);
                if (facing == null || facing != CameraCharacteristics.LENS_FACING_BACK) continue;
                float[] focals = cc.get(CameraCharacteristics.LENS_INFO_AVAILABLE_FOCAL_LENGTHS);
                android.util.SizeF sensor = cc.get(CameraCharacteristics.SENSOR_INFO_PHYSICAL_SIZE);
                if (focals != null && focals.length > 0 && sensor != null && sensor.getHeight() > 0f) {
                    // Approximate vertical focal length in pixels for a 480px-tall analysis stream.
                    focalPx = (focals[0] / sensor.getHeight()) * 480f;
                }
                break;
            }
        } catch (Exception ignored) {
        }
    }

    @Override
    public void onSensorChanged(SensorEvent event) {
        if (!sNativeLoaded || event == null) return;
        int type = event.sensor.getType();
        if (type == Sensor.TYPE_ACCELEROMETER) {
            System.arraycopy(event.values, 0, lastAccel, 0, 3);
            return;
        }
        if (type == Sensor.TYPE_MAGNETIC_FIELD) {
            System.arraycopy(event.values, 0, lastMag, 0, 3);
            hasMagSample = true;
            return;
        }
        if (type != Sensor.TYPE_GYROSCOPE) return;
        // Idea 7: raw gyro+accel+mag fusion stream (Mahony-style in native code).
        nativeSubmitImuRaw(event.values[0], event.values[1], event.values[2],
                lastAccel[0], lastAccel[1], lastAccel[2],
                lastMag[0], lastMag[1], lastMag[2], hasMagSample ? 1 : 0, event.timestamp);
        if (lastGyroNs > 0L) {
            float dt = (event.timestamp - lastGyroNs) * 1e-9f;
            if (dt > 0f && dt < 0.25f) {
                float radToDeg = 57.29578f;
                float pitchDelta = event.values[0] * dt * radToDeg;
                float yawDelta = event.values[1] * dt * radToDeg;
                nativeSubmitImu(yawDelta, pitchDelta, event.timestamp);
            }
        }
        lastGyroNs = event.timestamp;
    }

    @Override
    public void onAccuracyChanged(Sensor sensor, int accuracy) {
    }
}
