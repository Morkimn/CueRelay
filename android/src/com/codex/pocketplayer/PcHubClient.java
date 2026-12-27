package com.codex.pocketplayer;

import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.os.Handler;
import org.json.JSONArray;
import org.json.JSONObject;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.RejectedExecutionException;
import java.util.function.Consumer;

/**
 * Local continuity client for Windows Hub endpoints: quick actions, clipboard/URL sharing, and audio outputs.
 */
final class PcHubClient implements AutoCloseable {
    static final class AudioOutput {
        final String id, name;
        final boolean isDefault;

        AudioOutput(String id, String name, boolean isDefault) {
            this.id = id;
            this.name = name;
            this.isDefault = isDefault;
        }
    }

    private final Context context;
    private final Handler ui;
    private final ExecutorService executor = Executors.newSingleThreadExecutor();
    private boolean closed;

    PcHubClient(Context context, Handler ui) {
        this.context = context.getApplicationContext();
        this.ui = ui;
    }

    void sendAction(String action, Consumer<Boolean> callback) {
        run((client, address) -> {
            client.json(address, "/hub/action", new JSONObject().put("action", action), true, 4000);
            return true;
        }, ok -> callback.accept(Boolean.TRUE.equals(ok)));
    }

    void pushClipboard(String text, boolean openUrl, Consumer<Boolean> callback) {
        if (text == null || text.isEmpty()) { callback.accept(false); return; }
        String safe = text.length() > 32768 ? text.substring(0, 32768) : text;
        run((client, address) -> {
            client.json(address, "/hub/clipboard",
                new JSONObject().put("text", safe).put("openUrl", openUrl), true, 4000);
            return true;
        }, ok -> callback.accept(Boolean.TRUE.equals(ok)));
    }

    void pullClipboard(Consumer<String> callback) {
        run((client, address) -> {
            JSONObject reply = client.json(address, "/hub/clipboard", null, true, 4000);
            return reply.optString("text", null);
        }, callback);
    }

    void listAudioOutputs(Consumer<List<AudioOutput>> callback) {
        run((client, address) -> {
            JSONObject reply = client.json(address, "/hub/audio", null, true, 4000);
            JSONArray array = reply.optJSONArray("devices");
            List<AudioOutput> list = new ArrayList<>();
            if (array != null) {
                for (int i = 0; i < array.length(); i++) {
                    JSONObject item = array.optJSONObject(i);
                    if (item == null) continue;
                    list.add(new AudioOutput(item.optString("id"), item.optString("name"), item.optBoolean("isDefault")));
                }
            }
            return list;
        }, callback);
    }

    void selectAudioOutput(String id, Consumer<Boolean> callback) {
        run((client, address) -> {
            client.json(address, "/hub/audio", new JSONObject().put("id", id), true, 4000);
            return true;
        }, ok -> callback.accept(Boolean.TRUE.equals(ok)));
    }

    static String readPhoneClipboard(Context context) {
        ClipboardManager cm = context.getSystemService(ClipboardManager.class);
        if (cm == null || !cm.hasPrimaryClip()) return "";
        ClipData clip = cm.getPrimaryClip();
        if (clip == null || clip.getItemCount() == 0) return "";
        CharSequence text = clip.getItemAt(0).coerceToText(context);
        return text == null ? "" : text.toString();
    }

    static void writePhoneClipboard(Context context, String text) {
        ClipboardManager cm = context.getSystemService(ClipboardManager.class);
        if (cm != null) cm.setPrimaryClip(ClipData.newPlainText("CueRelay", text));
    }

    private interface Task<T> {
        T call(DeskClient client, String address) throws Exception;
    }

    private <T> void run(Task<T> task, Consumer<T> callback) {
        Pairing pairing = PhoneLink.connection(context);
        String address = PhoneLink.activeAddress;
        if (closed || pairing == null || address == null) {
            callback.accept(null);
            return;
        }
        try {
            executor.execute(() -> {
                T result = null;
                try {
                    result = task.call(new DeskClient(pairing), address);
                } catch (Exception ignored) { }
                T finalResult = result;
                ui.post(() -> {
                    if (!closed) callback.accept(finalResult);
                });
            });
        } catch (RejectedExecutionException stopped) {
            callback.accept(null);
        }
    }

    @Override public void close() {
        closed = true;
        executor.shutdownNow();
    }
}
