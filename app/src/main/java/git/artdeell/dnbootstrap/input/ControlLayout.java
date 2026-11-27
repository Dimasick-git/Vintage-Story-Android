package git.artdeell.dnbootstrap.input;

import android.content.Context;
import git.artdeell.dnbootstrap.MainActivity;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.os.SystemClock;
import android.util.AttributeSet;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewConfiguration;

import java.util.HashMap;
import java.util.Map;

import git.artdeell.dnbootstrap.glfw.GLFW;
import git.artdeell.dnbootstrap.glfw.GrabListener;
import git.artdeell.dnbootstrap.glfw.KeyCodes;
import git.artdeell.dnbootstrap.glfw.MouseCodes;

public final class ControlLayout extends LoadableButtonLayout implements GrabListener {
    private static final int NO_POINTER = -1;
    private static final int FORWARD = 1;
    private static final int SPRINT = 16;
    private static final int SHIFT_MODIFIER = 1;
    private static final int CTRL_MODIFIER = 2;
    private static final int HOLD_DELAY_MS = 300;
    private static final float RUN_MARKER = 1.57f;
    private static final int[] MOVEMENT_KEYS = {
        KeyCodes.GLFW_KEY_W, KeyCodes.GLFW_KEY_A, KeyCodes.GLFW_KEY_S, KeyCodes.GLFW_KEY_D
    };

    private final Map<Integer, Press> buttons = new HashMap<>();
    private final Paint stickPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private int cameraId = NO_POINTER;
    private int menuId = NO_POINTER;
    private int menuScrollId = NO_POINTER;
    private int stickId = NO_POINTER;
    private int minimapId = NO_POINTER;
    private float minimapStartX, minimapStartY;
    private long minimapDownAt;
    private boolean minimapTap;
    private float menuStartX, menuStartY, menuScrollY, menuScrollRemainder;
    private boolean menuDragging, menuScrolling;
    private boolean crouching;
    private float cameraX, cameraY;
    private float aimStartX, aimStartY;
    private boolean turning;
    private int heldInteraction = NO_POINTER;
    private int tapInteraction = NO_POINTER;
    private int tapStartTick;
    private long tapDeadline;
    private final int lookSlop;
    private float stickX, stickY;
    private int movement;
    private int modifiers;
    private boolean autoRun;
    private boolean grabbed;
    private int gameScreen = -1;
    private boolean secondaryClick;
    private boolean russianUi;
    private int menuMouseButton = MouseCodes.GLFW_MOUSE_BUTTON_LEFT;
    private final Runnable beginHold = () -> {
        if (grabbed && GLFW.isGrabbing() && cameraId != NO_POINTER && !turning) {
            stopTap();
            heldInteraction = aimTarget() == 0 ? MouseCodes.GLFW_MOUSE_BUTTON_RIGHT
                    : MouseCodes.GLFW_MOUSE_BUTTON_LEFT;
            sendInteraction(heldInteraction, true);
        }
    };
    private final Runnable releaseTap = new Runnable() {
        @Override
        public void run() {
            if (tapInteraction == NO_POINTER) return;
            if (worldInputTick() - tapStartTick >= 2 || SystemClock.uptimeMillis() >= tapDeadline) {
                stopTap();
            } else {
                postDelayed(this, 16);
            }
        }
    };
    private final Runnable checkGameUi = new Runnable() {
        @Override
        public void run() {
            if (gameScreen != readGameScreen()) updateMode();
            boolean russian = isRussianUi();
            if (russianUi != russian) {
                russianUi = russian;
                for (int i = 0; i < getChildCount(); i++) updateVisibility(getChildAt(i));
            }
            if (hasWindowFocus() && takeKeyboardRequest() && getContext() instanceof SoftInputCallback) {
                ((SoftInputCallback) getContext()).requestSoftInput();
            }
            if (hasWindowFocus() && getContext() instanceof MainActivity) {
                MainActivity activity = (MainActivity) getContext();
                String target = takeOpenTarget();
                if (target != null) activity.openGameTarget(target);
                if (readGameScreen() == 0 && takeWorldClosed()) activity.onGameWorldClosed();
            }
            postDelayed(this, 60);
        }
    };

    public ControlLayout(Context context, AttributeSet attrs) {
        super(context, attrs, 0, 0);
        lookSlop = ViewConfiguration.get(context).getScaledTouchSlop();
        setWillNotDraw(false);
    }

    @Override
    protected void onAttachedToWindow() {
        super.onAttachedToWindow();
        GLFW.addGrabListener(this);
        updateMode();
        post(checkGameUi);
    }

    @Override
    protected void onDetachedFromWindow() {
        removeCallbacks(checkGameUi);
        releaseAll();
        super.onDetachedFromWindow();
    }

    @Override
    public void onWindowFocusChanged(boolean focused) {
        super.onWindowFocusChanged(focused);
        if (!focused) releaseAll();
    }

    @Override
    public boolean onInterceptTouchEvent(MotionEvent event) {
        return true;
    }

    @Override
    public boolean onTouchEvent(MotionEvent event) {
        if (getWidth() == 0 || getHeight() == 0) return false;
        if (gameScreen != readGameScreen() || grabbed != (gameScreen == 1 && GLFW.isGrabbing())) updateMode();
        int pointer = event.getActionIndex();
        switch (event.getActionMasked()) {
            case MotionEvent.ACTION_DOWN:
                releaseContacts();
                begin(event.getPointerId(pointer), event.getX(pointer), event.getY(pointer));
                break;
            case MotionEvent.ACTION_POINTER_DOWN:
                if (!grabbed && menuId != NO_POINTER && !menuDragging && !menuScrolling
                        && hitButton(event.getX(pointer), event.getY(pointer)) == null) {
                    menuScrollId = event.getPointerId(pointer);
                    menuScrollY = (event.getY(event.findPointerIndex(menuId)) + event.getY(pointer)) * 0.5f;
                    menuScrolling = true;
                    moveMenuCursor(menuStartX, menuStartY);
                    break;
                }
                if (menuScrolling) break;
                begin(event.getPointerId(pointer), event.getX(pointer), event.getY(pointer));
                break;
            case MotionEvent.ACTION_MOVE:
                if (menuScrolling) {
                    scrollMenu(event);
                    break;
                }
                for (int i = 0; i < event.getPointerCount(); i++) {
                    move(event.getPointerId(i), event.getX(i), event.getY(i));
                }
                break;
            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_POINTER_UP:
                int id = event.getPointerId(pointer);
                if (id == minimapId) {
                    float x = event.getX(pointer), y = event.getY(pointer);
                    move(id, x, y);
                    if (minimapTap && SystemClock.uptimeMillis() - minimapDownAt < HOLD_DELAY_MS) {
                        hitMinimap(x, y, true);
                    }
                    minimapId = NO_POINTER;
                    break;
                }
                if (id == menuId && !menuScrolling) {
                    if (!menuDragging) startMenuClick();
                    moveMenuCursor(event.getX(pointer), event.getY(pointer));
                }
                if (id == cameraId) move(id, event.getX(pointer), event.getY(pointer));
                end(id);
                break;
            case MotionEvent.ACTION_CANCEL:
                releaseAll();
                break;
        }
        return true;
    }

    private void begin(int id, float x, float y) {
        if (grabbed && autoRun && stickId == NO_POINTER && Math.hypot(x - stickCenterX(),
                y - (stickCenterY() - stickRadius() * RUN_MARKER)) <= stickRadius() * 0.34f) {
            autoRun = false;
            stopStick();
            return;
        }
        ControlButton button = hitButton(x, y);
        if (button != null) {
            for (Press press : buttons.values()) {
                if (press.button == button) return;
            }
            Press press = new Press(button);
            buttons.put(id, press);
            if (press.toggleCrouch) {
                setCrouching(!crouching);
            } else if (press.modifier != 0) {
                if (press.modifier == SHIFT_MODIFIER) cancelSprint();
                syncModifiers();
            } else if (!press.releaseAction && !press.selectSecondaryClick) {
                button.onTouchState(true);
            }
            if (button.controlButtonData.keyCodes[0] == KeyCodes.GLFW_KEY_T
                    && getContext() instanceof SoftInputCallback) {
                postDelayed(((SoftInputCallback) getContext())::requestSoftInput, 100);
            }
            button.setPressed(true);
            return;
        }
        if (!grabbed) {
            if (menuId != NO_POINTER) return;
            menuId = id;
            menuStartX = x;
            menuStartY = y;
            moveMenuCursor(x, y);
            return;
        }
        if (hitMinimap(x, y, false)) {
            if (minimapId == NO_POINTER) {
                minimapId = id;
                minimapStartX = x;
                minimapStartY = y;
                minimapDownAt = SystemClock.uptimeMillis();
                minimapTap = true;
            }
            return;
        }
        int slot = hotbarSlot(x, y);
        if (slot >= 0) {
            int key = slot == 9 ? KeyCodes.GLFW_KEY_0 : KeyCodes.GLFW_KEY_1 + slot;
            GLFW.sendKeyEvent(key, true, 0);
            GLFW.sendKeyEvent(key, false, 0);
            return;
        }
        float radius = stickRadius();
        if (stickId == NO_POINTER &&
                Math.hypot(x - stickCenterX(), y - stickCenterY()) <= radius * 1.16f) {
            autoRun = false;
            stickId = id;
            moveStick(x, y);
            return;
        }
        if (cameraId == NO_POINTER && x >= getWidth() * 0.4f) {
            cameraId = id;
            turning = false;
            cameraX = aimStartX = x;
            cameraY = aimStartY = y;
            postDelayed(beginHold, HOLD_DELAY_MS);
        }
    }

    private void move(int id, float x, float y) {
        if (id == minimapId) {
            if (Math.hypot(x - minimapStartX, y - minimapStartY) >= lookSlop) {
                minimapTap = false;
            }
        } else if (id == stickId) {
            moveStick(x, y);
        } else if (id == menuId) {
            if (!menuDragging && Math.hypot(x - menuStartX, y - menuStartY) >= lookSlop) startMenuClick();
            moveMenuCursor(x, y);
        } else if (id == cameraId) {
            if (x == cameraX && y == cameraY) return;
            if (!turning) {
                if (Math.hypot(x - aimStartX, y - aimStartY) < lookSlop) return;
                turning = true;
                // A drag before the hold is a camera gesture. Once an action is
                // held, let the player aim and move without releasing the tool.
                removeCallbacks(beginHold);
            }
            GLFW.sendRelativeMousePos((x - cameraX) / getWidth(), (y - cameraY) / getHeight());
            cameraX = x;
            cameraY = y;
        }
    }

    private void end(int id) {
        if (id == stickId) stopStick();
        if (id == cameraId) {
            boolean tap = !turning && heldInteraction == NO_POINTER;
            stopInteraction();
            cameraId = NO_POINTER;
            if (tap && GLFW.isGrabbing()) {
                int button = aimTarget() == 2 ? MouseCodes.GLFW_MOUSE_BUTTON_LEFT
                        : MouseCodes.GLFW_MOUSE_BUTTON_RIGHT;
                tapWorld(button);
            }
        }
        if (id == menuId) {
            menuId = NO_POINTER;
            if (menuDragging) sendClick(false);
            menuDragging = false;
        }
        if (id == menuScrollId) menuScrollId = NO_POINTER;
        Press press = buttons.remove(id);
        if (press != null) {
            press.button.setPressed(false);
            if (press.modifier != 0) {
                syncModifiers();
            } else if (press.selectSecondaryClick) {
                secondaryClick = !secondaryClick;
                press.button.setSelected(secondaryClick);
            } else if (!press.toggleCrouch) {
                press.button.onTouchState(false);
            }
        }
    }

    private void releaseAll() {
        autoRun = false;
        stopTap();
        releaseContacts();
        setCrouching(false);
    }

    private void releaseContacts() {
        stopStick();
        stopInteraction();
        cameraId = NO_POINTER;
        minimapId = NO_POINTER;
        if (menuDragging) sendClick(false);
        menuId = NO_POINTER;
        menuScrollId = NO_POINTER;
        menuDragging = menuScrolling = false;
        menuScrollRemainder = 0;
        for (Press press : buttons.values()) {
            press.button.setPressed(false);
            if (press.modifier == 0 && !press.toggleCrouch && !press.releaseAction && !press.selectSecondaryClick) {
                press.button.onTouchState(false);
            }
        }
        buttons.clear();
        syncModifiers();
    }

    private void stopInteraction() {
        removeCallbacks(beginHold);
        if (heldInteraction != NO_POINTER) {
            sendInteraction(heldInteraction, false);
            heldInteraction = NO_POINTER;
        }
    }

    private static void sendInteraction(int button, boolean pressed) {
        GLFW.sendMouseEvent(button, pressed ? 1 : 0, 0);
    }

    private void tapWorld(int button) {
        if (tapInteraction == button) return;
        stopTap();
        tapInteraction = button;
        sendInteraction(button, true);
        tapStartTick = worldInputTick();
        tapDeadline = SystemClock.uptimeMillis() + 500;
        // Keep the button down through the game's input poll, even when a
        // visible frame takes longer than the original touch gesture.
        postDelayed(releaseTap, 16);
    }

    private void stopTap() {
        removeCallbacks(releaseTap);
        if (tapInteraction == NO_POINTER) return;
        sendInteraction(tapInteraction, false);
        tapInteraction = NO_POINTER;
    }

    @Override
    public void onGrabState(boolean isGrabbing) {
        post(this::updateMode);
    }

    private void updateMode() {
        if (!isAttachedToWindow()) return;
        int screen = readGameScreen();
        boolean next = screen == 1 && GLFW.isGrabbing();
        if (grabbed != next || gameScreen != screen) {
            releaseAll();
            secondaryClick = false;
        }
        grabbed = next;
        gameScreen = screen;
        for (int i = 0; i < getChildCount(); i++) updateVisibility(getChildAt(i));
        invalidate();
    }

    @Override
    public void onViewAdded(View child) {
        super.onViewAdded(child);
        updateVisibility(child);
    }

    private void updateVisibility(View child) {
        if (child instanceof ControlButton) {
            ControlButton button = (ControlButton) child;
            boolean selector = isSecondaryClickSelector(button);
            if (selector) child.setSelected(secondaryClick);
            if (button.isCrouchToggle()) child.setSelected(crouching);
            button.updateKnownLabel(russianUi);
            var visibility = button.getVisibilityConfiguration();
            boolean visible = grabbed ? visibility.showInGame : visibility.showInMenu;
            if (gameScreen < 0 || (selector && gameScreen != 2)
                    || (gameScreen == 0 && modifierFor(button) != 0)) visible = false;
            child.setVisibility(visible ? VISIBLE : GONE);
        }
    }

    private ControlButton hitButton(float x, float y) {
        for (int i = getChildCount() - 1; i >= 0; i--) {
            View child = getChildAt(i);
            if (child instanceof ControlButton && child.getVisibility() == VISIBLE &&
                    child.getLeft() <= x && x < child.getRight() &&
                    child.getTop() <= y && y < child.getBottom()) {
                return (ControlButton) child;
            }
        }
        return null;
    }

    private void moveMenuCursor(float x, float y) {
        GLFW.sendMenuCursor(x / getWidth(), y / getHeight());
    }

    private void sendClick(boolean pressed) {
        GLFW.sendMouseEvent(menuMouseButton, pressed ? 1 : 0, 0);
    }

    private void startMenuClick() {
        menuDragging = true;
        moveMenuCursor(menuStartX, menuStartY);
        menuMouseButton = secondaryClick ? MouseCodes.GLFW_MOUSE_BUTTON_RIGHT
                : MouseCodes.GLFW_MOUSE_BUTTON_LEFT;
        secondaryClick = false;
        for (int i = 0; i < getChildCount(); i++) updateVisibility(getChildAt(i));
        sendClick(true);
    }

    private void scrollMenu(MotionEvent event) {
        int first = event.findPointerIndex(menuId);
        int second = event.findPointerIndex(menuScrollId);
        if (first < 0 || second < 0) return;
        float centerY = (event.getY(first) + event.getY(second)) * 0.5f;
        float pixelsPerStep = 32 * getResources().getDisplayMetrics().density;
        menuScrollRemainder += (centerY - menuScrollY) / pixelsPerStep;
        menuScrollY = centerY;
        int steps = (int) menuScrollRemainder;
        if (steps != 0) {
            menuScrollRemainder -= steps;
            GLFW.sendScrollEvent(0, steps);
        }
    }

    private void setCrouching(boolean active) {
        if (crouching == active) return;
        crouching = active;
        setTouchCrouch(active);
        if (active) cancelSprint();
        for (int i = 0; i < getChildCount(); i++) updateVisibility(getChildAt(i));
    }

    private void cancelSprint() {
        autoRun = false;
        setMovement(stickId == NO_POINTER ? 0 : MotionDirections.keys(stickX, stickY, movement));
        invalidate();
    }

    private void moveStick(float x, float y) {
        float dx = (x - stickCenterX()) / stickRadius();
        float dy = (y - stickCenterY()) / stickRadius();
        float norm = (float) Math.max(1, Math.hypot(dx, dy));
        stickX = dx / norm;
        stickY = dy / norm;
        boolean canSprint = !crouching && (modifiers & SHIFT_MODIFIER) == 0;
        if (canSprint && -dy >= RUN_MARKER - 0.12f && Math.abs(dx) <= 0.52f) autoRun = true;
        if (dy >= 0.35f) autoRun = false;
        int next = MotionDirections.keys(stickX, stickY, movement);
        if (autoRun) {
            next = FORWARD | SPRINT;
        } else if (canSprint && (next & FORWARD) != 0 && -dy >= ((movement & SPRINT) != 0 ? 0.68f : 0.84f)
                && -dy > Math.abs(dx)) {
            next |= SPRINT;
        }
        setMovement(next);
        invalidate();
    }

    private void stopStick() {
        stickId = NO_POINTER;
        stickX = stickY = 0;
        setMovement(autoRun ? FORWARD | SPRINT : 0);
        invalidate();
    }

    private void setMovement(int next) {
        int changed = movement ^ next;
        for (int i = 0; i < MOVEMENT_KEYS.length; i++) {
            int bit = 1 << i;
            if ((changed & bit) != 0) GLFW.sendKeyEvent(MOVEMENT_KEYS[i], (next & bit) != 0, 0);
        }
        movement = next;
        syncModifiers();
    }

    private void syncModifiers() {
        int next = (movement & SPRINT) != 0 ? CTRL_MODIFIER : 0;
        for (Press press : buttons.values()) next |= press.modifier;
        int changed = modifiers ^ next;
        if ((changed & SHIFT_MODIFIER) != 0) {
            GLFW.sendKeyEvent(KeyCodes.GLFW_KEY_LEFT_SHIFT, (next & SHIFT_MODIFIER) != 0, 0);
        }
        if ((changed & CTRL_MODIFIER) != 0) {
            GLFW.sendKeyEvent(KeyCodes.GLFW_KEY_LEFT_CONTROL, (next & CTRL_MODIFIER) != 0, 0);
        }
        modifiers = next;
    }

    private float stickRadius() {
        float maxRadius = 65 * getResources().getDisplayMetrics().density;
        return Math.min(maxRadius, getHeight() * 0.19f);
    }

    private float stickCenterX() {
        return getPaddingLeft() + stickRadius() * 1.27f;
    }

    private float stickCenterY() {
        return getHeight() - getPaddingBottom() - stickRadius() * 1.27f;
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        if (!grabbed) return;
        float x = stickCenterX(), y = stickCenterY(), radius = stickRadius();
        stickPaint.setColor(0x73222520);
        canvas.drawCircle(x, y, radius, stickPaint);
        stickPaint.setColor(0x90f3e5c9);
        canvas.drawCircle(x + stickX * radius * 0.65f, y + stickY * radius * 0.65f, radius * 0.34f, stickPaint);
        if (autoRun || (stickId != NO_POINTER && (movement & SPRINT) != 0)) {
            float markerY = y - radius * RUN_MARKER;
            stickPaint.setColor(autoRun ? 0xd695702f : 0x99222520);
            canvas.drawCircle(x, markerY, radius * 0.27f, stickPaint);
            stickPaint.setColor(0xffefe1c4);
            stickPaint.setStrokeWidth(radius * 0.045f);
            canvas.drawLine(x, markerY + radius * 0.12f, x, markerY - radius * 0.10f, stickPaint);
            canvas.drawLine(x - radius * 0.10f, markerY, x, markerY - radius * 0.10f, stickPaint);
            canvas.drawLine(x + radius * 0.10f, markerY, x, markerY - radius * 0.10f, stickPaint);
        }
    }

    private static boolean isSecondaryClickSelector(ControlButton button) {
        return !button.getVisibilityConfiguration().showInGame &&
                button.controlButtonData.keyCodes[0] == KeyCodes.SPECIAL_KEY_MOUSE_RIGHT;
    }

    private static int modifierFor(ControlButton button) {
        if (button.isCrouchToggle() || button.controlButtonData.keyCodes[1] != 0) return 0;
        int key = button.controlButtonData.keyCodes[0];
        if (key == KeyCodes.GLFW_KEY_LEFT_SHIFT) return SHIFT_MODIFIER;
        if (key == KeyCodes.GLFW_KEY_LEFT_CONTROL) return CTRL_MODIFIER;
        return 0;
    }

    private static native int readGameScreen();
    private static native boolean takeKeyboardRequest();
    private static native String takeOpenTarget();
    private static native boolean takeWorldClosed();

    public boolean isInMenu() {
        return readGameScreen() == 0;
    }
    private static native int hotbarSlot(float x, float y);
    private static native boolean hitMinimap(float x, float y, boolean open);
    private static native int aimTarget();
    private static native int worldInputTick();
    private static native void setTouchCrouch(boolean active);
    private static native boolean isRussianUi();

    private static final class Press {
        final ControlButton button;
        final boolean releaseAction;
        final boolean selectSecondaryClick;
        final boolean toggleCrouch;
        final int modifier;

        Press(ControlButton button) {
            this.button = button;
            this.selectSecondaryClick = isSecondaryClickSelector(button);
            this.toggleCrouch = button.isCrouchToggle();
            this.modifier = modifierFor(button);
            this.releaseAction = button.controlButtonData.keyCodes[0] == KeyCodes.SPECIAL_KEY_OPEN_EDITOR ||
                    button.controlButtonData.keyCodes[0] == KeyCodes.SPECIAL_KEY_OPEN_KEYBOARD;
        }
    }
}
