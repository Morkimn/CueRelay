package com.codex.pocketplayer;

import android.content.Context;
import android.os.Handler;
import android.os.SystemClock;
import org.json.JSONObject;
import java.io.IOException;
import java.net.SocketTimeoutException;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.RejectedExecutionException;
import javax.net.ssl.SSLException;

/**
 * Coordinates the two-step QR/code pairing handshake with Windows CueRelay.
 */
final class PairingController implements AutoCloseable {
    interface Listener {
        void onPairingStarted();
        void onVerificationReady(String computer, String checkCode, Runnable onUserConfirmed);
        void onPairingSucceeded();
        void onPairingFailed(String message);
        void onPairingCancelled();
    }

    private final Context context;
    private final Handler ui;
    private final Listener listener;
    private final ExecutorService executor = Executors.newSingleThreadExecutor();
    private Flow active;
    private boolean closed;

    PairingController(Context context, Handler ui, Listener listener) {
        this.context = context.getApplicationContext();
        this.ui = ui;
        this.listener = listener;
    }

    boolean isPairing() { return active != null; }

    void start(String code) {
        if (closed || active != null) return;
        final Pairing invitation;
        try { invitation = Pairing.fromQr(code); }
        catch (IllegalArgumentException error) {
            listener.onPairingFailed(UiText.text(context, "Открой новый QR-код в обновлённом CueRelay на Windows."));
            return;
        }
        Flow flow = new Flow(invitation);
        active = flow;
        Diagnostics.record(context, "pairing", "invite_scanned", null);
        listener.onPairingStarted();
        runSafely(() -> requestPairing(flow));
    }

    void cancel() {
        Flow flow = active;
        if (flow == null) return;
        synchronized (flow) { flow.cancelled = true; }
        active = null;
        listener.onPairingCancelled();
        if (flow.saved) PhoneLink.start(context, "refresh", null);
    }

    private void requestPairing(Flow flow) {
        try {
            DeskClient client = new DeskClient(flow.invitation);
            JSONObject body = new JSONObject()
                .put("code", flow.invitation.secret)
                .put("id", flow.id)
                .put("device", PhoneMedia.deviceName(context));
            for (String address : flow.invitation.addresses) {
                if (flow.cancelled) return;
                try {
                    JSONObject answer = client.json(address, "/pair/request", body, false, 2200);
                    String check = answer.getString("check");
                    if (!check.matches("[0-9]{6}")) throw new IOException();
                    String computer = answer.optString("computer");
                    ui.post(() -> {
                        if (!isCurrent(flow)) return;
                        listener.onVerificationReady(computer, check, () -> runSafely(() -> waitForApproval(flow, client, address)));
                    });
                    return;
                } catch (DeskClient.Status status) {
                    Diagnostics.record(context, "pairing", status.code == 403 ? "invitation_rejected" : "http_error", status);
                    if (status.code == 403) {
                        fail(flow, UiText.text(context, "Этот QR-код больше не действует. Обнови его на ПК."));
                        return;
                    }
                } catch (SSLException error) {
                    Diagnostics.record(context, "pairing", "tls_failed", error);
                } catch (SocketTimeoutException error) {
                    Diagnostics.record(context, "pairing", "peer_timeout", error);
                } catch (Exception error) {
                    Diagnostics.record(context, "pairing", "peer_request_failed", error);
                }
            }
            fail(flow, UiText.text(context, "Не удалось связаться с ПК. Проверь, что CueRelay установлен и запущен на ПК, а телефон подключён к основной сети Wi-Fi. Затем обнови QR-код."));
        } catch (Exception ignored) {
            fail(flow, UiText.text(context, "Не удалось создать защищённое подключение."));
        }
    }

    private void waitForApproval(Flow flow, DeskClient client, String address) {
        long deadline = SystemClock.elapsedRealtime() + 180_000;
        List<String> addresses = new ArrayList<>(flow.invitation.addresses);
        addresses.remove(address);
        addresses.add(0, address);
        boolean reachedPc = false;
        try {
            JSONObject request = new JSONObject().put("id", flow.id);
            while (!flow.cancelled && SystemClock.elapsedRealtime() < deadline) {
                JSONObject answer = null;
                String respondingAddress = null;
                for (String peer : addresses) {
                    if (flow.cancelled || SystemClock.elapsedRealtime() >= deadline) break;
                    try {
                        answer = client.json(peer, "/pair/result", request, false, 2500);
                        respondingAddress = peer;
                        break;
                    } catch (DeskClient.Status error) {
                        if (error.code == 403) {
                            fail(flow, UiText.text(context, "Запрос закрыт или истёк. Открой новый QR-код."));
                            return;
                        }
                    } catch (IOException ignored) {
                        // The QR can contain several LAN addresses for the same pinned computer.
                    }
                }
                if (respondingAddress != null) {
                    reachedPc = true;
                    addresses.remove(respondingAddress);
                    addresses.add(0, respondingAddress);
                }
                if (answer != null && "denied".equals(answer.optString("status"))) {
                    fail(flow, UiText.text(context, "Запрос отклонён на компьютере."));
                    return;
                }
                if (answer != null && "approved".equals(answer.optString("status"))) {
                    Pairing invitation = flow.invitation;
                    Pairing saved = new Pairing(invitation.fingerprint, invitation.addresses, invitation.port,
                        answer.getString("token"), answer.getString("computer"));
                    if (!saved.secret.matches("[A-Za-z0-9_-]{43}")) throw new IOException();
                    synchronized (flow) {
                        if (flow.cancelled) return;
                        Pairing previous = PhoneLink.connection(context);
                        boolean differentComputer = previous == null || !previous.fingerprint.equals(saved.fingerprint);
                        try {
                            saved.save(context, answer.getString("theme"), answer.optString("accent", "green"),
                                differentComputer, answer.optBoolean("syncAppearance", true));
                        } catch (Exception error) {
                            fail(flow, UiText.text(context, "Не удалось сохранить защищённую привязку на телефоне. Разблокируй телефон и попробуй снова."));
                            return;
                        }
                        saved.rememberAddress(context, respondingAddress);
                        PhoneLink.setConnection(context, saved);
                        flow.saved = true;
                        Diagnostics.record(context, "pairing", "credentials_saved", null);
                    }
                    ui.post(() -> {
                        if (!isCurrent(flow)) return;
                        cancel();
                        listener.onPairingSucceeded();
                    });
                    return;
                }
                Thread.sleep(800);
            }
            if (!flow.cancelled) {
                fail(flow, reachedPc
                    ? UiText.text(context, "Время подтверждения истекло. Открой новый QR-код.")
                    : UiText.text(context, "Во время подтверждения телефон потерял связь с компьютером. Проверь локальную сеть и открой новый QR-код."));
            }
        } catch (InterruptedException stopped) {
            Thread.currentThread().interrupt();
        } catch (Exception error) {
            fail(flow, UiText.text(context, "Не удалось завершить привязку."));
        }
    }

    private boolean isCurrent(Flow flow) {
        return !closed && active == flow && !flow.cancelled;
    }

    private void fail(Flow flow, String message) {
        Diagnostics.record(context, "pairing", "failed", null);
        ui.post(() -> {
            if (!isCurrent(flow)) return;
            cancel();
            listener.onPairingFailed(message);
        });
    }

    private void runSafely(Runnable task) {
        try { executor.execute(task); }
        catch (RejectedExecutionException ignored) { }
    }

    @Override public void close() {
        closed = true;
        if (active != null) active.cancelled = true;
        active = null;
        executor.shutdownNow();
    }

    private static final class Flow {
        final Pairing invitation;
        final String id = UUID.randomUUID().toString().replace("-", "");
        volatile boolean cancelled;
        boolean saved;

        Flow(Pairing invitation) { this.invitation = invitation; }
    }
}
