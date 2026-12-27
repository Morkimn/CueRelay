package com.codex.pocketplayer;

import android.app.KeyguardManager;
import android.content.Context;
import android.os.PowerManager;
import android.util.Log;
import android.view.KeyEvent;

final class SpenProbe {
    static final String PREFERENCE = "spen-probe";
    static final String TV_COMMANDS = "spen-tv-commands";
    private static volatile boolean activityResumed;

    enum Command {
        NONE("", "Без действия", false),
        SELECT("select", "Выбрать", false), BACK("back", "Назад", false),
        HOME("home", "Домой", false),
        LEFT("left", "Влево", false), RIGHT("right", "Вправо", false),
        UP("up", "Вверх", false), DOWN("down", "Вниз", false),
        TOGGLE("toggle", "Воспроизвести / пауза", true),
        PREVIOUS("previous", "Предыдущий трек", true), NEXT("next", "Следующий трек", true);

        final String operation, label;
        final boolean media;

        Command(String operation, String label, boolean media) {
            this.operation = operation;
            this.label = label;
            this.media = media;
        }
    }

    enum Gesture {
        CLICK("click", "Одиночное нажатие", KeyEvent.KEYCODE_PAGE_UP, Command.SELECT),
        DOUBLE_CLICK("double_click", "Двойное нажатие", KeyEvent.KEYCODE_PAGE_DOWN, Command.BACK),
        SWIPE_LEFT("swipe_left", "Взмах влево", KeyEvent.KEYCODE_DPAD_LEFT, Command.LEFT),
        SWIPE_RIGHT("swipe_right", "Взмах вправо", KeyEvent.KEYCODE_DPAD_RIGHT, Command.RIGHT),
        SWIPE_UP("swipe_up", "Взмах вверх", KeyEvent.KEYCODE_DPAD_UP, Command.UP),
        SWIPE_DOWN("swipe_down", "Взмах вниз", KeyEvent.KEYCODE_DPAD_DOWN, Command.DOWN),
        CIRCLE_CCW("circle_ccw", "Круг против часовой стрелки", KeyEvent.KEYCODE_MOVE_HOME, Command.PREVIOUS),
        CIRCLE_CW("circle_cw", "Круг по часовой стрелке", KeyEvent.KEYCODE_MOVE_END, Command.NEXT);

        final String slot, label;
        final int key;
        final Command defaultCommand;

        Gesture(String slot, String label, int key, Command defaultCommand) {
            this.slot = slot;
            this.label = label;
            this.key = key;
            this.defaultCommand = defaultCommand;
        }

        Command command(Context context) {
            String saved = Pairing.prefs(context).getString("spen-command-" + slot, defaultCommand.name());
            try { return Command.valueOf(saved); }
            catch (IllegalArgumentException invalid) { return defaultCommand; }
        }

        void assign(Context context, Command command) {
            Pairing.prefs(context).edit().putString("spen-command-" + slot, command.name()).apply();
        }
    }

    private static final Gesture[] GESTURES = Gesture.values();

    static boolean enabled(Context context) {
        return Pairing.prefs(context).getBoolean(PREFERENCE, false);
    }

    static boolean handleAirAction(Context context, KeyEvent key, java.util.function.Consumer<Gesture> received) {
        if (!enabled(context)) return false;
        boolean pressed = key.getAction() == KeyEvent.ACTION_DOWN && key.getRepeatCount() == 0;
        if (key.getKeyCode() == KeyEvent.KEYCODE_UNKNOWN && pressed)
            record(context, "unmapped_key_scan_" + key.getScanCode());
        for (Gesture gesture : GESTURES) {
            if (gesture.key != key.getKeyCode()) continue;
            if (pressed) {
                record(context, "air_slot_" + gesture.slot + "_" + KeyEvent.keyCodeToString(key.getKeyCode()));
                received.accept(gesture);
            }
            return true;
        }
        return false;
    }

    static void activity(Context context, boolean resumed) {
        activityResumed = resumed;
        if (enabled(context)) record(context, resumed ? "activity_resumed" : "activity_paused");
    }

    static void mediaButton(Context context, KeyEvent key) {
        if (enabled(context) && key != null && key.getAction() == KeyEvent.ACTION_DOWN && key.getRepeatCount() == 0)
            record(context, "media_button_" + KeyEvent.keyCodeToString(key.getKeyCode()));
    }

    static void transport(Context context, String action) {
        if (enabled(context)) record(context, "media_transport_" + action);
    }

    static void record(Context context, String event) {
        PowerManager power = context.getSystemService(PowerManager.class);
        KeyguardManager keyguard = context.getSystemService(KeyguardManager.class);
        String state = power != null && !power.isInteractive() ? "screen_off" :
            keyguard != null && keyguard.isKeyguardLocked() ? "locked" : "unlocked";
        String entry = event + "_" + (activityResumed ? "resumed" : "paused") + "_" + state;
        Diagnostics.record(context, "spen", entry, null);
        if (BuildProfile.DEV) Log.i("CueRelaySpen", entry);
    }

    private SpenProbe() { }
}
