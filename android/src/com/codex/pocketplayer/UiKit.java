package com.codex.pocketplayer;

import android.animation.ValueAnimator;
import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.animation.OvershootInterpolator;
import android.view.animation.PathInterpolator;
import android.widget.Button;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;
import java.util.Locale;

/**
 * Reusable Android UI primitives, styling, and micro-interaction helpers.
 */
final class UiKit {
    private final Context context;
    private final Typeface regularFont, mediumFont;
    boolean dark;
    int panel, raised, text, accent, onAccent;

    UiKit(Context context, Typeface regularFont, Typeface mediumFont) {
        this.context = context;
        this.regularFont = regularFont;
        this.mediumFont = mediumFont;
    }

    void applyTheme(boolean dark, Appearance.Palette palette) {
        this.dark = dark;
        this.panel = palette.panel;
        this.raised = palette.raised;
        this.text = palette.text;
        this.accent = palette.accent;
        this.onAccent = palette.onAccent;
    }

    int dp(int value) { return Math.round(value * context.getResources().getDisplayMetrics().density); }

    LinearLayout column() {
        LinearLayout view = new LinearLayout(context);
        view.setOrientation(LinearLayout.VERTICAL);
        return view;
    }

    LinearLayout row() {
        LinearLayout view = new LinearLayout(context);
        view.setGravity(Gravity.CENTER_VERTICAL);
        return view;
    }

    void gap(LinearLayout container, int size) { container.addView(new View(context), full(size)); }

    LinearLayout.LayoutParams full(int height) { return new LinearLayout.LayoutParams(-1, dp(height)); }

    LinearLayout card(LinearLayout parent) {
        LinearLayout card = column();
        card.setBackground(shape(panel, 29));
        card.setPadding(dp(18), dp(19), dp(18), dp(18));
        parent.addView(card);
        return card;
    }

    TextView label(String value, int size, int color, boolean bold) {
        TextView view = new TextView(context);
        view.setText(value);
        view.setTextSize(size);
        view.setTextColor(color);
        view.setTypeface(bold ? mediumFont : regularFont);
        return view;
    }

    ImageView icon(int resource, String description, int tint, int padding) {
        ImageView view = new ImageView(context);
        if (resource != 0) view.setImageResource(resource);
        view.setScaleType(ImageView.ScaleType.CENTER_INSIDE);
        view.setPadding(dp(padding), dp(padding), dp(padding), dp(padding));
        if (tint != 0) view.setColorFilter(tint);
        if (description != null) view.setContentDescription(description);
        return view;
    }

    Button button(String value, boolean primary, Runnable click) {
        Button view = new Button(context);
        view.setTypeface(mediumFont);
        view.setText(value);
        view.setAllCaps(false);
        view.setTextSize(15);
        view.setTextColor(primary ? onAccent : text);
        view.setBackground(ripple(primary ? accent : raised, 15));
        view.setOnClickListener(v -> click.run());
        return view;
    }

    static void enabled(View view, boolean enabled) {
        view.setEnabled(enabled);
        view.setAlpha(enabled ? 1f : .45f);
    }

    static void springPress(View button) {
        button.setOnTouchListener((view, event) -> {
            if (!ValueAnimator.areAnimatorsEnabled()) return false;
            switch (event.getActionMasked()) {
                case MotionEvent.ACTION_DOWN:
                    view.animate().scaleX(.93f).scaleY(.93f).setDuration(85)
                        .setInterpolator(new PathInterpolator(.2f, .8f, .2f, 1)).start();
                    break;
                case MotionEvent.ACTION_UP:
                case MotionEvent.ACTION_CANCEL:
                    view.animate().scaleX(1).scaleY(1).setDuration(260)
                        .setInterpolator(new OvershootInterpolator(1.05f)).start();
                    break;
                default: break;
            }
            return false;
        });
    }

    RippleDrawable ripple(int color, int radius) { return ripple(shape(color, radius)); }

    RippleDrawable ripple(GradientDrawable surface) {
        GradientDrawable mask = (GradientDrawable) surface.getConstantState().newDrawable().mutate();
        mask.setColor(Color.WHITE);
        return new RippleDrawable(ColorStateList.valueOf(dark ? 0x28ffffff : 0x23000000), surface, mask);
    }

    GradientDrawable corners(int color, int topLeft, int topRight, int bottomRight, int bottomLeft) {
        GradientDrawable surface = shape(color, 0);
        surface.setCornerRadii(new float[]{dp(topLeft), dp(topLeft), dp(topRight), dp(topRight),
            dp(bottomRight), dp(bottomRight), dp(bottomLeft), dp(bottomLeft)});
        return surface;
    }

    GradientDrawable shape(int color, int radius) {
        GradientDrawable shape = new GradientDrawable();
        shape.setColor(color);
        shape.setCornerRadius(dp(radius));
        return shape;
    }

    static String formatTime(long ms) {
        long seconds = Math.max(0, ms) / 1000;
        return seconds >= 3600
            ? String.format(Locale.ROOT, "%d:%02d:%02d", seconds / 3600, seconds / 60 % 60, seconds % 60)
            : String.format(Locale.ROOT, "%d:%02d", seconds / 60, seconds % 60);
    }
}
