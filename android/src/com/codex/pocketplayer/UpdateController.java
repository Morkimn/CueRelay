package com.codex.pocketplayer;

import android.content.Context;
import android.content.Intent;
import android.os.Handler;
import android.os.SystemClock;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.RejectedExecutionException;
import java.util.function.Consumer;

/**
 * Coordinates GitHub Releases update checks and verified APK installation.
 */
final class UpdateController implements AutoCloseable {
    private final Context context;
    private final Handler ui;
    private final Runnable onChanged;
    private final ExecutorService executor = Executors.newSingleThreadExecutor();
    private ReleaseUpdates.Release available;
    private String status = "";
    private boolean checking, installing, closed;
    private long nextCheckAt;

    UpdateController(Context context, Handler ui, Runnable onChanged) {
        this.context = context.getApplicationContext();
        this.ui = ui;
        this.onChanged = onChanged;
    }

    ReleaseUpdates.Release available() { return available; }
    String status() { return status; }
    boolean isBusy() { return checking || installing; }

    void checkIfDue() {
        if (!BuildProfile.DEV && SystemClock.elapsedRealtime() >= nextCheckAt) check();
    }

    void check() {
        if (closed || checking || installing) return;
        checking = true;
        nextCheckAt = SystemClock.elapsedRealtime() + 6L * 60 * 60 * 1000;
        status = UiText.text(context, "Проверяем GitHub…");
        onChanged.run();
        try {
            executor.execute(() -> {
                ReleaseUpdates.Release release = null;
                String nextStatus = "";
                boolean checked = false;
                try {
                    release = ReleaseUpdates.check(context);
                    checked = true;
                    if (release == null) nextStatus = UiText.text(context, "Версия актуальна");
                    Diagnostics.record(context, "updates", release == null ? "up_to_date" : "update_available", null);
                } catch (Exception error) {
                    nextStatus = UiText.text(context, "Не удалось проверить обновления. Попробуй позже.");
                    Diagnostics.record(context, "updates", "check_failed", error);
                }
                ReleaseUpdates.Release result = release;
                String message = nextStatus;
                boolean succeeded = checked;
                ui.post(() -> {
                    if (closed) return;
                    checking = false;
                    if (succeeded) available = result;
                    status = message;
                    onChanged.run();
                });
            });
        } catch (RejectedExecutionException stopped) {
            checking = false;
        }
    }

    void install(ReleaseUpdates.Release release, Consumer<Intent> launchInstaller, Runnable requestInstallPermission) {
        if (closed || installing || release == null) return;
        if (!context.getPackageManager().canRequestPackageInstalls()) {
            status = UiText.text(context, "Разреши установку для CueRelay в Android, затем снова нажми «Скачать и установить».");
            onChanged.run();
            requestInstallPermission.run();
            return;
        }
        installing = true;
        status = UiText.text(context, "Загружаем и проверяем APK…");
        onChanged.run();
        try {
            executor.execute(() -> {
                Intent installer = null;
                try { installer = ReleaseUpdates.downloadInstaller(context, release); }
                catch (Exception error) { Diagnostics.record(context, "updates", "download_failed", error); }
                Intent verified = installer;
                ui.post(() -> {
                    if (closed) return;
                    installing = false;
                    status = UiText.text(context, "Не удалось подготовить обновление.");
                    if (verified != null) {
                        try {
                            launchInstaller.accept(verified);
                            status = UiText.text(context, "Подтверди установку в Android.");
                            Diagnostics.record(context, "updates", "installer_started", null);
                        } catch (RuntimeException error) {
                            Diagnostics.record(context, "updates", "installer_failed", error);
                        }
                    }
                    onChanged.run();
                });
            });
        } catch (RejectedExecutionException stopped) {
            installing = false;
        }
    }

    @Override public void close() {
        closed = true;
        executor.shutdownNow();
    }
}
