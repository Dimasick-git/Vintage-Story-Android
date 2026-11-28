package git.artdeell.dnbootstrap.input.editor;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.ColorFilter;
import android.graphics.DashPathEffect;
import android.graphics.Paint;
import android.graphics.PixelFormat;
import android.graphics.Rect;
import android.graphics.drawable.Drawable;
import android.util.AttributeSet;
import android.util.Log;
import android.view.MotionEvent;
import android.view.View;
import android.widget.Toast;

import androidx.annotation.NonNull;
import androidx.annotation.Nullable;

import java.io.IOException;

import git.artdeell.dnbootstrap.R;
import git.artdeell.dnbootstrap.input.ControlButton;
import git.artdeell.dnbootstrap.input.LoadableButtonLayout;
import git.artdeell.dnbootstrap.input.model.ControlButtonData;
import git.artdeell.dnbootstrap.input.model.LayoutDescription;

public class ControlEditorLayout extends LoadableButtonLayout {
    private final GridDrawable background;
    private final GlobalSettingsDialog globalSettings;
    private int gridWidth, gridHeight;
    private LayoutEditorDialog editorDialog;
    private final Paint movementGuide = new Paint(Paint.ANTI_ALIAS_FLAG);
    private int movementPointer = -1;
    private boolean movingMarker;
    private float touchOffsetX, touchOffsetY;

    public ControlEditorLayout(@NonNull Context context) {
        this(context, null);
    }

    public ControlEditorLayout(@NonNull Context context, @Nullable AttributeSet attrs) {
        this(context, attrs, 0);
    }

    public ControlEditorLayout(@NonNull Context context, @Nullable AttributeSet attrs, int defStyleAttr) {
        this(context, attrs, defStyleAttr, 0);
    }

    public ControlEditorLayout(@NonNull Context context, @Nullable AttributeSet attrs, int defStyleAttr, int defStyleRes) {
        super(context, attrs, defStyleAttr, defStyleRes, false);
        float density = getResources().getDisplayMetrics().density;
        movementGuide.setStrokeWidth(density);
        movementGuide.setPathEffect(new DashPathEffect(new float[]{5 * density, 4 * density}, 0));
        setBackground(background = new GridDrawable());
        globalSettings = new GlobalSettingsDialog(this);
        setOnClickListener(v -> showLayoutSettings());
    }

    public void showLayoutSettings() {
        globalSettings.show(getContext());
    }

    void restoreDefaultLayout() {
        try {
            load(defaultLayout());
            requestLayout();
        } catch (IOException | RuntimeException error) {
            Log.e("VintageStory", "Could not load the default controls", error);
            Toast.makeText(getContext(), R.string.grid_layout_reset_failed, Toast.LENGTH_LONG).show();
        }
    }

    @Override
    protected void onDetachedFromWindow() {
        super.onDetachedFromWindow();
        if(editorDialog != null) editorDialog.hide();
        globalSettings.hide();
    }

    @Override
    public void onViewAdded(View child) {
        super.onViewAdded(child);
        child.setOnTouchListener(new EditModeTouchListener());
    }

    @Override
    protected void onLayout(boolean changed, int l, int t, int r, int b) {
        super.onLayout(changed, l, t, r, b);
        background.updateBounds();
        gridWidth = (r - l - getPaddingLeft() - getPaddingRight()) / gridPitch;
        gridHeight = (b - t - getPaddingTop() - getPaddingBottom()) / gridPitch;
    }

    @Override
    protected void dispatchDraw(Canvas canvas) {
        super.dispatchDraw(canvas);
        float x = movementPad.x(), y = movementPad.y();
        float reach = movementPad.radius() * LayoutDescription.AUTO_RUN_DISTANCE_MAX * 0.01f;
        boolean aligned = Math.abs(movementPad.markerX() - x) < 1;
        movementGuide.setColor(aligned ? 0xdaf3cc73 : 0x90f3e5c9);
        canvas.drawLine(x, Math.max(getPaddingTop(), y - reach), x,
                Math.min(getHeight() - getPaddingBottom(), y + reach), movementGuide);
        movementPad.draw(canvas, 0, 0, true, true);
    }

    @Override
    public boolean onInterceptTouchEvent(MotionEvent event) {
        if (event.getActionMasked() == MotionEvent.ACTION_DOWN) {
            float x = event.getX();
            float y = event.getY();
            movingMarker = movementPad.hitsMarker(x, y);
            if (movingMarker || movementPad.hitsStick(x, y, 1)) {
                movementPointer = event.getPointerId(0);
                touchOffsetX = x - (movingMarker ? movementPad.markerX() : movementPad.x());
                touchOffsetY = y - (movingMarker ? movementPad.markerY() : movementPad.y());
                return true;
            }
        }
        return super.onInterceptTouchEvent(event);
    }

    @Override
    public boolean onTouchEvent(MotionEvent event) {
        if (movementPointer == -1) return super.onTouchEvent(event);
        int action = event.getActionMasked();
        int pointer = event.findPointerIndex(movementPointer);
        boolean releasing = (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_POINTER_UP)
                && pointer == event.getActionIndex();
        if (pointer >= 0 && (action == MotionEvent.ACTION_MOVE || releasing)) {
            float x = event.getX(pointer) - touchOffsetX;
            float y = event.getY(pointer) - touchOffsetY;
            if (movingMarker) movementPad.moveMarker(x, y);
            else movementPad.moveStick(x, y);
            invalidate();
        }
        if (releasing || action == MotionEvent.ACTION_CANCEL) movementPointer = -1;
        return true;
    }

    private static int clampPos(int val, int max) {
        return Math.max(0, Math.min(val, max));
    }

    private int snapPosition(float value, int start, int end, int viewSize) {
        int last = Math.max(start, end - viewSize);
        int snapped = start + Math.round((value - start) / gridPitch) * gridPitch;
        if (value >= last - gridPitch * 0.5f) return last;
        return Math.max(start, Math.min(snapped, last));
    }

    private void showEditorDialog(View target) {
        if(editorDialog != null) editorDialog.hide();
        if(!(target instanceof LayoutEditable)) return;
        LayoutEditable editable = (LayoutEditable) target;
        if(editorDialog == null || !editable.isCompatibleEditor(editorDialog)) {
            editorDialog = editable.createEditor();
        }
        editorDialog.show(editable);
    }

    public LayoutDescription saveToDisk() {
        LayoutDescription description = snapshotLayout();
        try {
            writeLayout(description);
            return description;
        } catch (IOException | RuntimeException error) {
            Log.e("VintageStory", "Could not save the touch controls", error);
            Toast.makeText(getContext(), R.string.grid_layout_save_failed, Toast.LENGTH_LONG).show();
            return null;
        }
    }

    public void addButton() {
        ControlButtonData data = ControlButtonData.createDefault();
        data.label = getResources().getString(R.string.grid_layout_new_button);
        LayoutParams bounds = data.layoutParams;
        findFreePosition(bounds);
        ControlButton button = new ControlButton(getContext(), data);
        addView(button);
        showEditorDialog(button);
    }

    float getGridPitchDp() {
        return gridPitchDp;
    }

    boolean isAutoAlign() {
        return autoAlign;
    }

    void setAutoAlign(boolean enabled) {
        autoAlign = enabled;
    }

    private void findFreePosition(LayoutParams bounds) {
        for (int y = 8; y + bounds.height <= gridHeight; y += bounds.height + 1) {
            for (int x = 2; x + bounds.width <= gridWidth; x += bounds.width + 1) {
                Rect area = new Rect(paddingLeft + x * gridPitch, paddingTop + y * gridPitch,
                        paddingLeft + (x + bounds.width) * gridPitch, paddingTop + (y + bounds.height) * gridPitch);
                boolean occupied = false;
                for (int i = 0; i < getChildCount(); i++) {
                    View child = getChildAt(i);
                    if (Rect.intersects(area, new Rect(child.getLeft(), child.getTop(), child.getRight(), child.getBottom()))) {
                        occupied = true;
                        break;
                    }
                }
                if (!occupied) {
                    bounds.offsetHorizontal = x;
                    bounds.offsetVertical = y;
                    return;
                }
            }
        }
    }

    private class EditModeTouchListener implements View.OnTouchListener {
        private float downRawX, downRawY, downX, downY;
        @Override
        public boolean onTouch(View view, MotionEvent motionEvent) {
            LayoutParams layoutParams = (LayoutParams) view.getLayoutParams();
            switch (motionEvent.getActionMasked()) {
                case MotionEvent.ACTION_DOWN: {
                    downRawX = motionEvent.getRawX();
                    downRawY = motionEvent.getRawY();
                    downX = downRawX - view.getX();
                    downY = downRawY - view.getY();
                } break;
                case MotionEvent.ACTION_MOVE: {
                    float newX = motionEvent.getRawX() - downX;
                    float newY = motionEvent.getRawY() - downY;
                    view.setX(snapPosition(newX, paddingLeft, getWidth() - getPaddingRight(), view.getWidth()));
                    view.setY(snapPosition(newY, paddingTop, getHeight() - getPaddingBottom(), view.getHeight()));
                } break;
                case MotionEvent.ACTION_UP: {
                    float lastRawX = motionEvent.getRawX();
                    float lastRawY = motionEvent.getRawY();
                    if(Math.abs(lastRawX - downRawX) < gridPitch && Math.abs(lastRawY - downRawY) < gridPitch) {
                        showEditorDialog(view);
                    }else {
                        applyViewPosition(view, layoutParams);
                    }
                    view.setTranslationX(0);
                    view.setTranslationY(0);
                }
                break;
                case MotionEvent.ACTION_CANCEL:
                    view.setTranslationX(0);
                    view.setTranslationY(0);
                    break;
            }
            return true;
        }

        private void applyViewPosition(View view, LayoutParams layoutParams) {
            int gridX = clampPos((int) ((view.getX() - paddingLeft) / gridPitch), gridWidth - layoutParams.width);
            int gridY = clampPos((int) ((view.getY() - paddingTop) / gridPitch), gridHeight - layoutParams.height);
            boolean autoAlign = ControlEditorLayout.this.autoAlign;
            if(layoutParams.alignmentVertical == LayoutParams.ALIGNMENT_CENTER || layoutParams.alignmentHorizontal == LayoutParams.ALIGNMENT_CENTER) {
                autoAlign = true;
            }
            if(autoAlign) {
                int halfwayX = getWidth() / 2;
                int halfwayY = getHeight() / 2;
                layoutParams.alignmentHorizontal = view.getX() < halfwayX ? LayoutParams.ALIGNMENT_LEFT : LayoutParams.ALIGNMENT_RIGHT;
                layoutParams.alignmentVertical = view.getY () < halfwayY ? LayoutParams.ALIGNMENT_TOP : LayoutParams.ALIGNMENT_BOTTOM;
            }
            switch (layoutParams.alignmentHorizontal) {
                case LayoutParams.ALIGNMENT_LEFT:
                    layoutParams.offsetHorizontal = gridX;
                    break;
                case LayoutParams.ALIGNMENT_RIGHT:
                    layoutParams.offsetHorizontal = gridWidth - gridX - layoutParams.width;
                    break;
            }
            switch (layoutParams.alignmentVertical) {
                case LayoutParams.ALIGNMENT_TOP:
                    layoutParams.offsetVertical = gridY;
                    break;
                case LayoutParams.ALIGNMENT_BOTTOM:
                    layoutParams.offsetVertical = gridHeight - gridY - layoutParams.height;
                    break;
            }
            view.setLayoutParams(layoutParams);
        }
    }

    private class GridDrawable extends Drawable {
        private static final int defaultLineColor = 0xFF1cc7ed;
        private static final int edgeLineColor = Color.RED;
        private final Paint linePaint = new Paint();
        private final Paint edgePaint = new Paint();
        private final Rect edgeRect = new Rect();
        private float[] gridLines = new float[0];
        public GridDrawable() {
            linePaint.setColor(defaultLineColor);
            linePaint.setStrokeWidth(1f);
            edgePaint.setColor(edgeLineColor);
            edgePaint.setStyle(Paint.Style.STROKE);
            edgePaint.setStrokeWidth(1f);
        }

        @Override
        public void draw(@NonNull Canvas canvas) {
            if (gridLines.length != 0) canvas.drawLines(gridLines, linePaint);
            canvas.drawRect(edgeRect, edgePaint);
        }

        public void updateBounds() {
            edgeRect.set(getBounds());
            edgeRect.left += paddingLeft;
            edgeRect.top += paddingTop;
            edgeRect.right -= getPaddingRight();
            edgeRect.bottom -= getPaddingBottom();
            int columns = Math.max(0, (edgeRect.width() - 1) / gridPitch);
            int rows = Math.max(0, (edgeRect.height() - 1) / gridPitch);
            int lineCount = columns + rows;
            if (gridLines.length != lineCount * 4) gridLines = new float[lineCount * 4];
            int index = 0;
            for (int column = 1; column <= columns; column++) {
                int x = edgeRect.left + column * gridPitch;
                gridLines[index++] = x;
                gridLines[index++] = edgeRect.top;
                gridLines[index++] = x;
                gridLines[index++] = edgeRect.bottom;
            }
            for (int row = 1; row <= rows; row++) {
                int y = edgeRect.top + row * gridPitch;
                gridLines[index++] = edgeRect.left;
                gridLines[index++] = y;
                gridLines[index++] = edgeRect.right;
                gridLines[index++] = y;
            }
        }

        @Override
        public void setBounds(@NonNull Rect bounds) {
            super.setBounds(bounds);
            updateBounds();
        }

        @Override
        public void setBounds(int left, int top, int right, int bottom) {
            super.setBounds(left, top, right, bottom);
            updateBounds();
        }

        @Override
        public int getOpacity() {
            return PixelFormat.TRANSLUCENT;
        }

        @Override
        public void setAlpha(int i) {

        }

        @Override
        public void setColorFilter(@Nullable ColorFilter colorFilter) {

        }
    }
}
