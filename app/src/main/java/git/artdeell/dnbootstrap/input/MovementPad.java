package git.artdeell.dnbootstrap.input;

import android.graphics.Canvas;
import android.graphics.Paint;
import android.view.View;

import git.artdeell.dnbootstrap.input.model.LayoutDescription;

/** Shared positions, hit areas and drawing for the editor and the in-game stick. */
public final class MovementPad {
    private static final float STICK_MARGIN = 1.27f;
    private static final float MARKER_MARGIN = 0.34f;
    private float positionX;
    private float positionY = 1;
    private float angle;
    private int distance = LayoutDescription.AUTO_RUN_DISTANCE_DEFAULT;

    private float left, top, right, bottom;
    private float minX, minY, maxX, maxY;
    private float x, y, radius = 1;
    private float markerOffsetX, markerOffsetY;
    private float directionX, directionY;
    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);

    void load(LayoutDescription layout) {
        positionX = Float.isFinite(layout.stickPositionX) ? clamp(layout.stickPositionX, 0, 1) : 0;
        positionY = Float.isFinite(layout.stickPositionY) ? clamp(layout.stickPositionY, 0, 1) : 1;
        angle = Float.isFinite(layout.autoRunAngle) ? layout.autoRunAngle : 0;
        setDistance(layout.autoRunDistancePercent);
    }

    void save(LayoutDescription layout) {
        layout.stickPositionX = positionX;
        layout.stickPositionY = positionY;
        layout.autoRunAngle = angle;
        layout.autoRunDistancePercent = distance;
    }

    public int distance() {
        return distance;
    }

    void setDistance(int percent) {
        distance = Math.max(LayoutDescription.AUTO_RUN_DISTANCE_MIN,
                Math.min(LayoutDescription.AUTO_RUN_DISTANCE_MAX, percent));
        updatePositions();
    }

    void layout(View view) {
        left = view.getPaddingLeft();
        top = view.getPaddingTop();
        right = view.getWidth() - view.getPaddingRight();
        bottom = view.getHeight() - view.getPaddingBottom();
        float density = view.getResources().getDisplayMetrics().density;
        radius = Math.max(1, Math.min(65 * density, Math.min(right - left, bottom - top) * 0.19f));
        updatePositions();
    }

    private void updatePositions() {
        directionX = (float) Math.sin(angle);
        directionY = -(float) Math.cos(angle);
        float pixels = radius * distance * 0.01f;
        markerOffsetX = directionX * pixels;
        markerOffsetY = directionY * pixels;
        float stickMargin = radius * STICK_MARGIN;
        float markerMargin = radius * MARKER_MARGIN;
        minX = left + Math.max(stickMargin, markerMargin - markerOffsetX);
        maxX = Math.max(minX, right - Math.max(stickMargin, markerMargin + markerOffsetX));
        minY = top + Math.max(stickMargin, markerMargin - markerOffsetY);
        maxY = Math.max(minY, bottom - Math.max(stickMargin, markerMargin + markerOffsetY));
        x = minX + positionX * (maxX - minX);
        y = minY + positionY * (maxY - minY);
    }

    public void moveStick(float x, float y) {
        this.x = clamp(x, minX, maxX);
        this.y = clamp(y, minY, maxY);
        if (minX < maxX) positionX = (this.x - minX) / (maxX - minX);
        if (minY < maxY) positionY = (this.y - minY) / (maxY - minY);
    }

    public void moveMarker(float targetX, float targetY) {
        float margin = MARKER_MARGIN * radius;
        float dx = clamp(targetX, left + margin, right - margin) - x;
        float dy = clamp(targetY, top + margin, bottom - margin) - y;
        // Snap near the stick's vertical axis (six degrees off center).
        if (Math.abs(dx) <= Math.abs(dy) * 0.105f) dx = 0;
        float percent = (float) Math.hypot(dx, dy) * 100 / radius;
        if (percent < LayoutDescription.AUTO_RUN_DISTANCE_MIN) return;
        float oldX = x;
        float oldY = y;
        angle = (float) Math.atan2(dx, -dy);
        // Round toward the stick so a marker at the edge cannot push it inward.
        setDistance((int) percent);
        moveStick(oldX, oldY);
    }

    public float x() { return x; }
    public float y() { return y; }
    public float radius() { return radius; }
    public float markerX() { return x + markerOffsetX; }
    public float markerY() { return y + markerOffsetY; }

    public boolean hitsStick(float touchX, float touchY, float scale) {
        return withinRadius(touchX - x, touchY - y, radius * scale);
    }

    public boolean hitsMarker(float touchX, float touchY) {
        return withinRadius(touchX - markerX(), touchY - markerY(), radius * MARKER_MARGIN);
    }

    public boolean reachesMarker(float dx, float dy) {
        float along = dx * directionX + dy * directionY;
        float across = dx * directionY - dy * directionX;
        return along >= distance * 0.01f - 0.12f && Math.abs(across) <= 0.52f;
    }

    private static boolean withinRadius(float dx, float dy, float radius) {
        return dx * dx + dy * dy <= radius * radius;
    }

    private static float clamp(float value, float min, float max) {
        return Math.max(min, Math.min(value, max));
    }

    public void draw(Canvas canvas, float stickX, float stickY, boolean showMarker, boolean autoRun) {
        paint.setColor(0x73222520);
        canvas.drawCircle(x, y, radius, paint);
        paint.setColor(0x90f3e5c9);
        canvas.drawCircle(x + stickX * radius * 0.65f, y + stickY * radius * 0.65f, radius * 0.34f, paint);
        if (!showMarker) return;
        float markerX = markerX();
        float markerY = markerY();
        paint.setColor(autoRun ? 0xd695702f : 0x99222520);
        canvas.drawCircle(markerX, markerY, radius * 0.27f, paint);
        paint.setColor(0xffefe1c4);
        paint.setStrokeWidth(radius * 0.045f);
        canvas.drawLine(markerX, markerY + radius * 0.12f, markerX, markerY - radius * 0.10f, paint);
        canvas.drawLine(markerX - radius * 0.10f, markerY, markerX, markerY - radius * 0.10f, paint);
        canvas.drawLine(markerX + radius * 0.10f, markerY, markerX, markerY - radius * 0.10f, paint);
    }
}
