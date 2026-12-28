package com.codex.pocketplayer;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioTrack;
import android.os.Build;
import android.os.IBinder;

import java.io.InputStream;
import java.util.concurrent.atomic.AtomicBoolean;
import javax.net.ssl.HttpsURLConnection;

/**
 * Foreground service that streams live WASAPI loopback PCM audio from the paired Windows PC
 * over the existing pinned-TLS LAN connection and plays it through Android AudioTrack.
 */
public final class PcAudioService extends Service {
    static final String ACTION_START = "com.codex.pocketplayer.AUDIO_STREAM_START";
    static final String ACTION_STOP = "com.codex.pocketplayer.AUDIO_STREAM_STOP";
    private static final String CHANNEL_ID = "cuerelay_pc_audio";
    private static final int NOTIFICATION_ID = 4207;

    static volatile boolean active;
    static volatile boolean connecting;
    static volatile String lastError = "";
    private static volatile Runnable stateListener;

    private final AtomicBoolean running = new AtomicBoolean();
    private volatile Thread worker;
    private volatile HttpsURLConnection activeConnection;

    static void setListener(Runnable listener) {
        stateListener = listener;
    }

    static void toggle(Context context) {
        if (active || connecting) stop(context);
        else start(context);
    }

    static void start(Context context) {
        Intent intent = new Intent(context, PcAudioService.class).setAction(ACTION_START);
        if (Build.VERSION.SDK_INT >= 26) context.startForegroundService(intent);
        else context.startService(intent);
    }

    static void stop(Context context) {
        Intent intent = new Intent(context, PcAudioService.class).setAction(ACTION_STOP);
        context.startService(intent);
    }

    private static void notifyState() {
        Runnable listener = stateListener;
        if (listener != null) listener.run();
    }

    @Override
    public IBinder onBind(Intent intent) { return null; }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        String action = intent == null ? ACTION_START : intent.getAction();
        if (ACTION_STOP.equals(action)) {
            stopStream();
            stopSelf();
            return START_NOT_STICKY;
        }
        startForegroundNotification();
        startStream();
        return START_NOT_STICKY;
    }

    @Override
    public void onDestroy() {
        stopStream();
        super.onDestroy();
    }

    private void startForegroundNotification() {
        NotificationManager nm = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
        if (nm != null && Build.VERSION.SDK_INT >= 26) {
            NotificationChannel ch = new NotificationChannel(
                CHANNEL_ID, "Звук с ПК", NotificationManager.IMPORTANCE_LOW);
            ch.setShowBadge(false);
            nm.createNotificationChannel(ch);
        }
        Pairing pairing = PhoneLink.connection(this);
        String pcName = pairing != null && pairing.name != null && !pairing.name.isEmpty() ? pairing.name : "Windows";
        PendingIntent openApp = PendingIntent.getActivity(this, 1,
            new Intent(this, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        PendingIntent stopIntent = PendingIntent.getService(this, 2,
            new Intent(this, PcAudioService.class).setAction(ACTION_STOP),
            PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder nb = Build.VERSION.SDK_INT >= 26
            ? new Notification.Builder(this, CHANNEL_ID)
            : new Notification.Builder(this);
        Notification notification = nb
            .setSmallIcon(R.drawable.ic_volume)
            .setContentTitle(UiText.text(this, "Звук с ПК") + " · " + pcName)
            .setContentText(UiText.text(this, "Идёт трансляция аудио по локальной сети"))
            .setContentIntent(openApp)
            .setOngoing(true)
            .addAction(new Notification.Action.Builder(0, UiText.text(this, "Остановить"), stopIntent).build())
            .build();
        if (Build.VERSION.SDK_INT >= 34) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK);
        } else {
            startForeground(NOTIFICATION_ID, notification);
        }
    }

    private void startStream() {
        if (!running.compareAndSet(false, true)) return;
        lastError = "";
        connecting = true;
        active = false;
        notifyState();

        worker = new Thread(() -> {
            AudioTrack track = null;
            HttpsURLConnection connection = null;
            try {
                Pairing pairing = PhoneLink.connection(this);
                if (pairing == null) {
                    lastError = "ПК не подключён";
                    return;
                }
                String address = PhoneLink.activeAddress;
                if ((address == null || address.isEmpty()) && !pairing.addresses.isEmpty()) {
                    address = pairing.addresses.get(0);
                }
                if (address == null || address.isEmpty()) {
                    lastError = "ПК недоступен";
                    return;
                }
                DeskClient client = new DeskClient(pairing);
                connection = client.openStream(address, "/hub/audio/stream", 4000);
                activeConnection = connection;

                int sampleRate = 48000;
                try {
                    String hdr = connection.getHeaderField("X-Audio-Sample-Rate");
                    if (hdr != null) {
                        int parsed = Integer.parseInt(hdr.trim());
                        if (parsed >= 8000 && parsed <= 192000) sampleRate = parsed;
                    }
                } catch (NumberFormatException ignored) { }

                int minBuf = AudioTrack.getMinBufferSize(sampleRate, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT);
                int frameBytes40ms = (sampleRate / 25) * 4;
                int bufferSize = Math.max(Math.max(minBuf, frameBytes40ms), 4096);

                AudioTrack.Builder tb = new AudioTrack.Builder()
                    .setAudioAttributes(new AudioAttributes.Builder()
                        .setUsage(AudioAttributes.USAGE_MEDIA)
                        .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
                        .build())
                    .setAudioFormat(new AudioFormat.Builder()
                        .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                        .setSampleRate(sampleRate)
                        .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
                        .build())
                    .setBufferSizeInBytes(bufferSize)
                    .setTransferMode(AudioTrack.MODE_STREAM);
                if (Build.VERSION.SDK_INT >= 26) {
                    tb.setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY);
                }
                track = tb.build();
                track.play();

                connecting = false;
                active = true;
                notifyState();

                byte[] buf = new byte[Math.max(1920, (sampleRate / 50) * 4)];
                try (InputStream input = connection.getInputStream()) {
                    int read;
                    while (running.get() && (read = input.read(buf)) != -1) {
                        if (read > 0) {
                            track.write(buf, 0, read, AudioTrack.WRITE_BLOCKING);
                        }
                    }
                }
            } catch (Exception ex) {
                if (running.get()) {
                    lastError = ex.getMessage() != null ? ex.getMessage() : "Ошибка трансляции";
                }
            } finally {
                running.set(false);
                connecting = false;
                active = false;
                activeConnection = null;
                if (track != null) {
                    try { track.stop(); } catch (Exception ignored) { }
                    try { track.release(); } catch (Exception ignored) { }
                }
                if (connection != null) {
                    try { connection.disconnect(); } catch (Exception ignored) { }
                }
                notifyState();
                stopSelf();
            }
        }, "pc-audio-stream");
        worker.start();
    }

    private void stopStream() {
        running.set(false);
        connecting = false;
        active = false;
        HttpsURLConnection conn = activeConnection;
        activeConnection = null;
        if (conn != null) {
            try { conn.disconnect(); } catch (Exception ignored) { }
        }
        Thread t = worker;
        worker = null;
        if (t != null) t.interrupt();
        notifyState();
    }
}
