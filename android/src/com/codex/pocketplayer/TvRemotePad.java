package com.codex.pocketplayer;

import android.content.Context;
import android.content.res.Configuration;
import android.graphics.Color;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;
import java.util.ArrayList;
import java.util.List;
import java.util.function.Consumer;

/**
 * Self-contained Android TV directional pad, OK button, and Back/Home navigation bar.
 */
final class TvRemotePad {
    private final Context context;
    private final UiKit kit;
    private final int dim;
    private final Consumer<String> navigate;
    private final List<View> keys = new ArrayList<>();
    private View container;
    private FrameLayout ring;
    private int ringLimit;
    private TextView note;

    TvRemotePad(Context context, UiKit kit, int dim, Consumer<String> navigate) {
        this.context = context;
        this.kit = kit;
        this.dim = dim;
        this.navigate = navigate;
    }

    void attachTo(LinearLayout parent) {
        keys.clear();
        LinearLayout pad = kit.column();
        container = pad;
        pad.setGravity(Gravity.CENTER_HORIZONTAL);
        LinearLayout.LayoutParams padSize = new LinearLayout.LayoutParams(-1, -2);
        padSize.topMargin = kit.dp(18);
        parent.addView(pad, padSize);

        Configuration config = context.getResources().getConfiguration();
        int diameter = Math.min(340, Math.min(config.screenWidthDp - 58, Math.max(156, config.screenHeightDp - 484)));
        ring = new FrameLayout(context);
        ringLimit = diameter;
        ring.setBackground(kit.shape(kit.raised, diameter));
        pad.addView(ring, new LinearLayout.LayoutParams(kit.dp(diameter), kit.dp(diameter)));

        int centerSize = Math.round(diameter * .39f);
        int edgeSize = (diameter - centerSize) / 2;
        placeKey(R.drawable.ic_right, -90, "Вверх", "up", Gravity.TOP | Gravity.CENTER_HORIZONTAL, edgeSize);
        placeKey(R.drawable.ic_left, 0, "Влево", "left", Gravity.START | Gravity.CENTER_VERTICAL, edgeSize);
        placeKey(R.drawable.ic_right, 0, "Вправо", "right", Gravity.END | Gravity.CENTER_VERTICAL, edgeSize);
        placeKey(R.drawable.ic_right, 90, "Вниз", "down", Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL, edgeSize);

        TextView select = kit.label("OK", 21, kit.accent, true);
        select.setGravity(Gravity.CENTER);
        select.setContentDescription(UiText.text(context, "Выбрать"));
        select.setBackground(kit.ripple(Appearance.mix(kit.raised, kit.accent, .22), centerSize));
        select.setOnClickListener(v -> navigate.accept("select"));
        UiKit.springPress(select);
        ring.addView(select, new FrameLayout.LayoutParams(kit.dp(centerSize), kit.dp(centerSize), Gravity.CENTER));
        keys.add(select);

        LinearLayout actions = kit.row();
        actions.setGravity(Gravity.CENTER);
        actions.setPadding(kit.dp(4), kit.dp(4), kit.dp(4), kit.dp(4));
        actions.setBackground(kit.shape(kit.raised, 30));
        kit.gap(pad, 13);
        LinearLayout.LayoutParams actionsSize = new LinearLayout.LayoutParams(-1, -2);
        actionsSize.setMargins(kit.dp(4), 0, kit.dp(4), 0);
        pad.addView(actions, actionsSize);
        addSystemKey(actions, R.drawable.ic_left, "Назад", "back", true);
        addSystemKey(actions, R.drawable.ic_home, "Домой", "home", false);

        note = kit.label(UiText.text(context, "Включи навигацию в настройках CueRelay на телевизоре."), 13, dim, false);
        note.setGravity(Gravity.CENTER);
        note.setPadding(0, kit.dp(12), 0, 0);
        pad.addView(note);
    }

    void fit(boolean hasTimeline) {
        if (ring == null) return;
        int diameter = hasTimeline ? Math.max(156, ringLimit - 35) : ringLimit;
        ViewGroup.LayoutParams outer = ring.getLayoutParams();
        if (outer.width == kit.dp(diameter)) return;
        outer.width = outer.height = kit.dp(diameter);
        ring.setLayoutParams(outer);
        int center = Math.round(diameter * .39f), edge = (diameter - center) / 2;
        for (int i = 0; i < ring.getChildCount(); i++) {
            View key = ring.getChildAt(i);
            ViewGroup.LayoutParams size = key.getLayoutParams();
            size.width = size.height = kit.dp(i == 4 ? center : edge);
            key.setLayoutParams(size);
            if (i != 4) {
                int padding = kit.dp((edge - 28) / 2);
                key.setPadding(padding, padding, padding, padding);
            }
        }
    }

    void refresh(TvController tv) {
        if (container == null) return;
        int visibility = Pairing.prefs(context).getBoolean("tv-navigation-pad", true) ? View.VISIBLE : View.GONE;
        container.setVisibility(visibility);
        note.setVisibility(tv.playback != null && !tv.navigation ? View.VISIBLE : View.GONE);
        for (View key : keys) {
            if (key.isEnabled() != tv.navigation) UiKit.enabled(key, tv.navigation);
        }
    }

    private void addSystemKey(LinearLayout actions, int glyph, String label, String command, boolean first) {
        ImageView key = createKey(glyph, 0, label, command, 14);
        boolean roundLeft = first != (context.getResources().getConfiguration().getLayoutDirection() == View.LAYOUT_DIRECTION_RTL);
        int left = roundLeft ? 26 : 12, right = roundLeft ? 12 : 26;
        key.setBackground(kit.ripple(kit.corners(Appearance.mix(kit.raised, kit.accent, .10), left, right, right, left)));
        LinearLayout.LayoutParams size = new LinearLayout.LayoutParams(0, kit.dp(56), 1);
        size.setMarginStart(first ? 0 : kit.dp(4));
        actions.addView(key, size);
    }

    private void placeKey(int glyph, int rotation, String label, String key, int gravity, int size) {
        ImageView button = createKey(glyph, rotation, label, key, (size - 28) / 2);
        ring.addView(button, new FrameLayout.LayoutParams(kit.dp(size), kit.dp(size), gravity));
    }

    private ImageView createKey(int glyph, int rotation, String label, String key, int padding) {
        ImageView button = kit.icon(glyph, UiText.text(context, label), kit.text, padding);
        button.setRotation(rotation);
        button.setBackground(kit.ripple(Color.TRANSPARENT, 28));
        button.setOnClickListener(v -> navigate.accept(key));
        UiKit.springPress(button);
        keys.add(button);
        return button;
    }
}
