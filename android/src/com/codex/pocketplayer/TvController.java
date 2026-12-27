package com.codex.pocketplayer;

import android.content.Context;
import android.net.nsd.NsdManager;
import android.net.nsd.NsdServiceInfo;
import android.os.Build;
import android.os.Handler;
import org.json.JSONObject;
import java.net.InetAddress;
import java.util.LinkedHashSet;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.RejectedExecutionException;
import java.util.function.Consumer;

final class TvController implements AutoCloseable {
    private final Context context;
    private final Handler ui;
    private final ExecutorService worker = Executors.newSingleThreadExecutor();
    private TvLink link;
    private Pairing destination;
    private NsdManager nsd;
    private NsdManager.DiscoveryListener discovery;
    private volatile String discoveredAddress;
    private boolean polling, closed;
    private int queued;
    private final Runnable tick = () -> request("state", null, null);
    Pairing paired;
    Playback playback;
    boolean navigation, powerMenu;
    String status = "", selected = "";

    TvController(Context context, Handler ui) {
        this.context = context.getApplicationContext();
        this.ui = ui;
        paired = Pairing.read(context, TvLink.STORAGE);
    }

    void polling(boolean enabled) {
        polling = enabled;
        ui.removeCallbacks(tick);
        if (enabled && paired != null) startDiscovery();
        else stopDiscovery();
        if (enabled && queued == 0) ui.post(tick);
    }

    void select(String id) {
        selected = id;
        if (playback != null) {
            android.graphics.Bitmap art = playback.selected != null && id.equals(playback.selected.id) ? playback.art : null;
            playback = playback.select(id, art);
        }
        refresh();
    }

    void refresh() { request("state", null, null); }

    void pair(String code, Consumer<Boolean> result) {
        final Pairing invite;
        try { invite = TvLink.invitation(code); }
        catch (IllegalArgumentException invalid) { result.accept(false); return; }
        if (closed) { result.accept(false); return; }
        try {
            worker.execute(() -> {
                Pairing saved = null;
                try {
                    JSONObject reply = new TvLink(context, invite).exchange("pair", null);
                    String token = reply.optString("token");
                    if (!TvLink.validToken(token)) throw new IllegalStateException();
                    Pairing candidate = new Pairing(invite.fingerprint, invite.addresses, invite.port, token, reply.optString("device"));
                    if (candidate.stored(context, TvLink.STORAGE).commit()) {
                        candidate.rememberAddress(context, invite.addresses.get(0));
                        saved = candidate;
                    }
                } catch (Exception error) { Diagnostics.record(context, "tv", "pair_failed", error); }
                Pairing target = saved;
                ui.post(() -> {
                    if (closed) return;
                    if (target != null) {
                        paired = target;
                        discoveredAddress = null;
                        playback = null;
                        selected = "";
                        navigation = false;
                        powerMenu = false;
                        if (polling) startDiscovery();
                    }
                    result.accept(target != null);
                    if (target != null) refresh();
                });
            });
        } catch (RejectedExecutionException stopped) {
            result.accept(false);
        }
    }

    void forget(Consumer<Boolean> result) { request("forget", null, result); }

    void send(String operation, Playback.Source source, long position) {
        if (source == null && !"volume".equals(operation)) return;
        try {
            JSONObject command = new JSONObject().put("action", operation).put("positionMs", position);
            if (source != null) command.put("id", source.id).put("title", source.title);
            request("command", command, null);
        } catch (org.json.JSONException ignored) { }
    }

    void navigate(String key) {
        try { request("navigation", new JSONObject().put("key", key), null); }
        catch (org.json.JSONException ignored) { }
    }

    private void startDiscovery() {
        if (closed || discovery != null || paired == null) return;
        nsd = context.getSystemService(NsdManager.class);
        if (nsd == null) return;
        discovery = new NsdManager.DiscoveryListener() {
            @Override public void onDiscoveryStarted(String type) { }
            @Override public void onDiscoveryStopped(String type) { }
            @Override public void onStartDiscoveryFailed(String type, int error) { }
            @Override public void onStopDiscoveryFailed(String type, int error) { }
            @Override public void onServiceLost(NsdServiceInfo info) {
                Pairing target = paired;
                if (target != null && TvLink.serviceName(target.fingerprint).equalsIgnoreCase(info.getServiceName()))
                    discoveredAddress = null;
            }
            @Override public void onServiceFound(NsdServiceInfo info) {
                Pairing target = paired;
                if (target == null || !TvLink.serviceName(target.fingerprint).equalsIgnoreCase(info.getServiceName())) return;
                try {
                    nsd.resolveService(info, new NsdManager.ResolveListener() {
                        @Override public void onResolveFailed(NsdServiceInfo service, int code) { }
                        @Override public void onServiceResolved(NsdServiceInfo service) {
                            if (closed || service.getPort() != TvLink.PORT) return;
                            if (Build.VERSION.SDK_INT >= 34) {
                                for (InetAddress address : service.getHostAddresses()) {
                                    String host = address.getHostAddress();
                                    if (Pairing.localAddress(host)) { discoveredAddress = host; return; }
                                }
                            } else if (service.getHost() != null) {
                                String host = service.getHost().getHostAddress();
                                if (Pairing.localAddress(host)) discoveredAddress = host;
                            }
                        }
                    });
                } catch (RuntimeException ignored) { }
            }
        };
        try { nsd.discoverServices(TvLink.SERVICE_TYPE, NsdManager.PROTOCOL_DNS_SD, discovery); }
        catch (RuntimeException ignored) { discovery = null; }
    }

    private void stopDiscovery() {
        if (nsd != null && discovery != null) {
            try { nsd.stopServiceDiscovery(discovery); } catch (RuntimeException ignored) { }
        }
        discovery = null;
    }

    private void request(String operation, JSONObject command, Consumer<Boolean> finished) {
        Pairing target = paired;
        if (closed || target == null || queued >= 8 || ("state".equals(operation) && queued > 0)) return;
        queued++;
        ui.removeCallbacks(tick);
        try {
            worker.execute(() -> {
                JSONObject reply = null;
                try {
                    if (destination != target) {
                        link = new TvLink(context, target);
                        destination = target;
                    }
                    LinkedHashSet<String> candidates = new LinkedHashSet<>();
                    String found = discoveredAddress;
                    if (Pairing.localAddress(found)) candidates.add(found);
                    String remembered = target.lastAddress(context);
                    if (Pairing.localAddress(remembered)) candidates.add(remembered);
                    candidates.addAll(target.addresses);
                    for (String candidate : candidates) {
                        try {
                            reply = link.exchange(operation, command, candidate);
                            target.rememberAddress(context, candidate);
                            break;
                        } catch (Exception ignored) { }
                    }
                } catch (Exception ignored) { }
                JSONObject state = reply;
                ui.post(() -> {
                    if (closed) return;
                    queued--;
                    boolean valid = state != null && !state.has("error");
                    if (paired == target) {
                        if ("forget".equals(operation) && (valid || (state != null && "unauthorized".equals(state.optString("error"))))) {
                            Pairing.prefs(context).edit().remove(TvLink.STORAGE).apply();
                            paired = null;
                            discoveredAddress = null;
                            stopDiscovery();
                            playback = null;
                            navigation = false;
                            powerMenu = false;
                            valid = true;
                        } else if (state != null && state.has("status")) {
                            status = state.optString("status");
                            navigation = state.optBoolean("navigation");
                            powerMenu = state.optBoolean("powerMenu");
                            try { playback = Playback.fromTv(state, selected, playback); }
                            catch (org.json.JSONException ignored) { playback = null; }
                        } else if (state == null || "unauthorized".equals(state.optString("error"))) {
                            playback = null;
                            navigation = false;
                            powerMenu = false;
                            status = state == null ? "" : "unauthorized";
                        }
                    }
                    if (finished != null) finished.accept(valid);
                    if (polling && paired != null && queued == 0)
                        ui.postDelayed(tick, "state".equals(operation) ? 1200 : 250);
                });
            });
        } catch (RejectedExecutionException stopped) {
            queued--;
            if (finished != null) finished.accept(false);
        }
    }

    @Override public void close() {
        closed = true;
        stopDiscovery();
        ui.removeCallbacks(tick);
        worker.shutdownNow();
    }
}
