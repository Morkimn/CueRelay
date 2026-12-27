package com.codex.pocketplayer;

import android.content.Context;

/**
 * Strategy interface abstracting controllable remote media targets on Android (PC vs Android TV).
 */
interface MediaTarget {
    boolean isTv();
    boolean isPaired();
    Playback playback();
    String selectedSourceId();
    String autoSelectSubtitle(Context context);
    String connectionStatusText(Context context, Playback state, boolean pairingInProgress);
    void selectSource(String id);
    void sendCommand(String command, Playback.Source source);
    void sendSeek(Playback.Source source, long positionMs);
    void sendVolume(int level);
    void refreshOrConfigure(Runnable openTvSettings);

    final class Pc implements MediaTarget {
        private final Context context;

        Pc(Context context) {
            this.context = context.getApplicationContext();
        }

        @Override public boolean isTv() { return false; }
        @Override public boolean isPaired() { return PhoneLink.connection(context) != null; }
        @Override public Playback playback() { return PhoneLink.playback; }
        @Override public String selectedSourceId() { return Pairing.prefs(context).getString("source", ""); }
        @Override public String autoSelectSubtitle(Context ctx) { return UiText.text(ctx, "Текущая сессия Windows"); }

        @Override public String connectionStatusText(Context ctx, Playback state, boolean pairingInProgress) {
            Pairing connection = PhoneLink.connection(ctx);
            String computer = connection == null ? "" : connection.name;
            String label = pairingInProgress ? UiText.text(ctx, "Подключаемся…")
                : state != null ? UiText.text(ctx, "Подключён")
                : PhoneLink.accessDenied ? UiText.text(ctx, "Нужна новая привязка")
                : UiText.text(ctx, "Нет связи");
            return computer.isEmpty() ? label : label + " · " + computer;
        }

        @Override public void selectSource(String id) {
            if (PhoneLink.playback != null) PhoneLink.start(context, "source", id);
        }

        @Override public void sendCommand(String command, Playback.Source source) {
            if (source != null) PhoneLink.start(context, command, source.id);
        }

        @Override public void sendSeek(Playback.Source source, long positionMs) {
            if (source != null) PhoneLink.start(context, "seek", source.id + ":" + positionMs);
        }

        @Override public void sendVolume(int level) {
            PhoneLink.start(context, "volume", Integer.toString(level));
        }

        @Override public void refreshOrConfigure(Runnable openTvSettings) {
            PhoneLink.start(context, "refresh", null);
        }
    }

    final class Tv implements MediaTarget {
        private final TvController controller;

        Tv(TvController controller) {
            this.controller = controller;
        }

        @Override public boolean isTv() { return true; }
        @Override public boolean isPaired() { return controller.paired != null; }
        @Override public Playback playback() { return controller.playback; }
        @Override public String selectedSourceId() { return controller.selected; }
        @Override public String autoSelectSubtitle(Context ctx) { return UiText.text(ctx, "Текущая сессия телевизора"); }

        @Override public String connectionStatusText(Context ctx, Playback state, boolean pairingInProgress) {
            if ("permission".equals(controller.status)) return UiText.text(ctx, "Нет доступа к плеерам");
            if (state != null) return UiText.text(ctx, "Подключён");
            if ("unauthorized".equals(controller.status)) return UiText.text(ctx, "Нужна новая привязка");
            return UiText.text(ctx, "Нет связи");
        }

        @Override public void selectSource(String id) { controller.select(id); }
        @Override public void sendCommand(String command, Playback.Source source) { controller.send(command, source, 0); }
        @Override public void sendSeek(Playback.Source source, long positionMs) { controller.send("seek", source, positionMs); }
        @Override public void sendVolume(int level) { controller.send("volume", null, level); }

        @Override public void refreshOrConfigure(Runnable openTvSettings) {
            if (controller.paired == null) openTvSettings.run();
            else controller.refresh();
        }
    }
}
