package git.artdeell.dnbootstrap.input.editor;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.ColorFilter;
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
        setBackground(background = new GridDrawable());
        globalSettings = new GlobalSettingsDialog(this);
        setOnClickListener((v)->globalSettings.show(getContext()));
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

    private static int clampPos(int val, int max) {
        return Math.max(0, Math.min(val, max));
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
                    int newGridX = clampPos((int)(newX / gridPitch), gridWidth - layoutParams.width);
                    int newGridY = clampPos((int)(newY / gridPitch), gridHeight - layoutParams.height);
                    view.setX(newGridX * gridPitch);
                    view.setY(newGridY * gridPitch);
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
        private final Rect bounds = new Rect();
        public GridDrawable() {
            linePaint.setColor(defaultLineColor);
            linePaint.setStrokeWidth(1f);
            edgePaint.setColor(edgeLineColor);
            edgePaint.setStyle(Paint.Style.STROKE);
            edgePaint.setStrokeWidth(1f);
        }

        @Override
        public void draw(@NonNull Canvas canvas) {
            int gridHLines = bounds.width() / gridPitch;
            int gridVLines = bounds.height() / gridPitch;
            for(int h = 1; h < gridHLines; h++) {
                int displayLine = bounds.left + h * gridPitch;
                canvas.drawLine(displayLine, edgeRect.top, displayLine, edgeRect.bottom, linePaint);
            }

            for(int v = 1; v <= gridVLines; v++) {
                int displayLine = bounds.top + v * gridPitch;
                canvas.drawLine(edgeRect.left, displayLine, edgeRect.right, displayLine, linePaint);
            }

            canvas.drawRect(edgeRect, edgePaint);
        }

        public void updateBounds() {
            bounds.set(getBounds());
            bounds.offset(paddingLeft, paddingTop);
            edgeRect.set(bounds);
            edgeRect.right = edgeRect.left + ((edgeRect.width() / gridPitch) * gridPitch);
            edgeRect.bottom = edgeRect.top + ((edgeRect.height() / gridPitch) * gridPitch);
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
