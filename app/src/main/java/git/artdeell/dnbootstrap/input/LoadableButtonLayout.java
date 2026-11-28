package git.artdeell.dnbootstrap.input;

import android.content.Context;
import android.content.res.TypedArray;
import android.os.Build;
import android.view.DisplayCutout;
import android.view.WindowInsets;
import android.util.AttributeSet;
import android.util.AtomicFile;
import android.util.Log;
import android.util.TypedValue;
import android.view.View;
import android.view.ViewGroup;

import androidx.annotation.NonNull;
import androidx.annotation.Nullable;

import com.google.gson.GsonBuilder;
import com.google.gson.JsonParseException;

import java.io.File;
import java.io.FileNotFoundException;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;

import git.artdeell.dnbootstrap.R;
import git.artdeell.dnbootstrap.glfw.KeyCodes;
import git.artdeell.dnbootstrap.input.model.ControlButtonData;
import git.artdeell.dnbootstrap.input.model.LayoutDescription;
import git.artdeell.dnbootstrap.input.model.ViewCreator;
import git.artdeell.dnbootstrap.input.model.ViewCreatorHelper;


public class LoadableButtonLayout extends ViewGroup {
    protected int gridPitch;
    protected int paddingLeft = 0;
    protected int paddingTop = 0;
    protected boolean autoAlign = true;
    protected float gridPitchDp;
    protected final MovementPad movementPad = new MovementPad();
    private int revision;

    public LoadableButtonLayout(@NonNull Context context, @Nullable AttributeSet attrs, int defStyleAttr, int defStyleRes) {
        this(context, attrs, defStyleAttr, defStyleRes, true);
    }

    protected LoadableButtonLayout(Context context, AttributeSet attrs, int defStyleAttr,
                                   int defStyleRes, boolean loadInitially) {
        super(context, attrs, defStyleAttr, defStyleRes);
        setGridPitch(10);
        if (loadInitially) loadAsync();
    }

    public LoadableButtonLayout(@NonNull Context context, @Nullable AttributeSet attrs, int defStyleAttr) {
        this(context, attrs, defStyleAttr, 0);
    }

    public LoadableButtonLayout(@NonNull Context context, @Nullable AttributeSet attrs) {
        this(context, attrs, 0);
    }

    public LoadableButtonLayout(@NonNull Context context) {
        this(context, null);
    }

    protected static GsonBuilder controlsGson() {
        return new GsonBuilder()
                .registerTypeAdapter(ViewCreator.class, new ViewCreatorHelper());
    }

    private LayoutDescription readLayout(InputStream stream) throws IOException {
        try (InputStreamReader reader = new InputStreamReader(stream, StandardCharsets.UTF_8)) {
            LayoutDescription layout = controlsGson().create().fromJson(reader, LayoutDescription.class);
            if (layout == null || layout.buttonList == null || !Float.isFinite(layout.gridPitch)
                    || layout.gridPitch < 1 || layout.gridPitch > 64) {
                throw new IOException("Invalid control layout");
            }
            for (ViewCreator creator : layout.buttonList) {
                if (!(creator instanceof ControlButtonData)) throw new IOException("Invalid control");
                ControlButtonData button = (ControlButtonData) creator;
                LayoutParams bounds = button.layoutParams;
                if (bounds == null || bounds.width < 1 || bounds.height < 1 || bounds.width > 200
                        || bounds.height > 200 || !bounds.hasValidAlignment()
                        || button.inputConfiguration == null || button.label == null
                        || button.keyCodes == null || button.keyCodes.length != 2) {
                    throw new IOException("Invalid button data");
                }
            }
            return layout;
        }
    }

    private AtomicFile layoutFile() {
        return new AtomicFile(new File(getContext().getFilesDir(), "layout.json"));
    }

    protected final LayoutDescription defaultLayout() throws IOException {
        return readLayout(getContext().getAssets().open("layout-default.json"));
    }

    private LayoutDescription readSavedLayout() throws IOException {
        LayoutDescription saved;
        try {
            saved = readLayout(layoutFile().openRead());
        } catch (FileNotFoundException missing) {
            return defaultLayout();
        } catch (IOException | JsonParseException | IllegalStateException invalid) {
            Log.w("VintageStory", "Could not read the saved controls", invalid);
            return defaultLayout();
        }
        if (saved.revision == 0) {
            LayoutDescription defaults = defaultLayout();
            for (ViewCreator creator : defaults.buttonList) {
                ControlButtonData button = (ControlButtonData) creator;
                int key = button.keyCodes[0];
                if (!button.isCrouchToggle() && (key == KeyCodes.GLFW_KEY_LEFT_SHIFT
                        || key == KeyCodes.GLFW_KEY_LEFT_CONTROL) && !hasMenuKey(saved, key)) {
                    saved.buttonList.add(button);
                }
            }
            saved.revision = defaults.revision;
        }
        return saved;
    }

    private static boolean hasMenuKey(LayoutDescription layout, int key) {
        for (ViewCreator creator : layout.buttonList) {
            ControlButtonData button = (ControlButtonData) creator;
            if (button.showInMenu && !button.isCrouchToggle()
                    && (button.keyCodes[0] == key || button.keyCodes[1] == key)) return true;
        }
        return false;
    }

    private void loadAsync() {
        new Thread(()-> {
            try {
                LayoutDescription description = readSavedLayout();
                post(() -> load(description));
            } catch (IOException | JsonParseException invalidDefaults) {
                Log.e("VintageStory", "Could not load the default controls", invalidDefaults);
            }
        }, "Load touch controls").start();
    }

    public LayoutDescription snapshotLayout() {
        LayoutDescription description = new LayoutDescription();
        description.gridPitch = gridPitchDp;
        description.revision = revision;
        description.autoAlign = autoAlign;
        movementPad.save(description);
        description.buttonList = new ArrayList<>(getChildCount());
        for (int i = 0; i < getChildCount(); i++) {
            View view = getChildAt(i);
            if (view instanceof ControlButton) {
                description.buttonList.add(new ControlButtonData(((ControlButton) view).controlButtonData));
            }
        }
        return description;
    }

    protected void writeLayout(LayoutDescription description) throws IOException {
        if (!hasMenuKey(description, KeyCodes.SPECIAL_KEY_OPEN_EDITOR)) {
            for (ViewCreator creator : defaultLayout().buttonList) {
                ControlButtonData button = (ControlButtonData) creator;
                if (button.showInMenu && button.keyCodes[0] == KeyCodes.SPECIAL_KEY_OPEN_EDITOR) {
                    description.buttonList.add(button);
                    break;
                }
            }
        }
        AtomicFile file = layoutFile();
        FileOutputStream stream = file.startWrite();
        try {
            stream.write(controlsGson().setPrettyPrinting().create().toJson(description).getBytes(StandardCharsets.UTF_8));
            file.finishWrite(stream);
        } catch (IOException | RuntimeException error) {
            file.failWrite(stream);
            throw error;
        }
    }

    public void load(LayoutDescription description) {
        Context context = getContext();
        removeAllViews();
        revision = description.revision;
        autoAlign = description.autoAlign;
        setGridPitch(description.gridPitch);
        movementPad.load(description);
        for(ViewCreator creator : description.buttonList) {
            addView(creator.createView(context));
        }
    }

    @Override
    public void removeAllViews() {
        onRemoveAllViews();
        super.removeAllViews();
    }

    private boolean isExactSize(int dim) {
        return dim != LayoutParams.WRAP_CONTENT && dim != LayoutParams.MATCH_PARENT;
    }

    private void layoutChild(View child, int w, int h) {
        LayoutParams layoutParams = (LayoutParams) child.getLayoutParams();
        if(!isExactSize(layoutParams.width) || !isExactSize(layoutParams.height))
            throw new RuntimeException("Exact view size is required for layout");
        int childWidth = Math.min(layoutParams.width, w) * gridPitch;
        int childHeight = Math.min(layoutParams.height, h) * gridPitch;
        int childMeasuredWidth = MeasureSpec.makeMeasureSpec(childWidth, MeasureSpec.EXACTLY);
        int childMeasuredHeight = MeasureSpec.makeMeasureSpec(childHeight, MeasureSpec.EXACTLY);
        child.measure(childMeasuredWidth, childMeasuredHeight);
        if(child.getMeasuredWidth() != childWidth && child.getMeasuredHeight() != childHeight)
            throw new RuntimeException("Child measure must return same dimensions");

        int childLeft = Math.max(paddingLeft, Math.min(computeChildLeft(w, layoutParams),
                paddingLeft + w * gridPitch - childWidth));

        int childTop = Math.max(paddingTop, Math.min(computeChildTop(h, layoutParams),
                paddingTop + h * gridPitch - childHeight));

        child.layout(childLeft, childTop, childLeft + childWidth, childTop + childHeight);
    }

    private int computeChildLeft(int w, LayoutParams layoutParams) {
        int childLeft;
        switch (layoutParams.alignmentHorizontal) {
            case LayoutParams.ALIGNMENT_LEFT:
                childLeft = layoutParams.offsetHorizontal * gridPitch;
                break;
            case LayoutParams.ALIGNMENT_RIGHT:
                childLeft = (w - layoutParams.offsetHorizontal - layoutParams.width) * gridPitch;
                break;
            case LayoutParams.ALIGNMENT_CENTER:
                childLeft = (w / 2 + layoutParams.offsetHorizontal) * gridPitch;
                break;
            default:
                throw new RuntimeException("Unknown horizontal alignment type "+ layoutParams.alignmentVertical);
        }

        childLeft += paddingLeft;
        return childLeft;
    }

    private int computeChildTop(int h, LayoutParams layoutParams) {
        int childTop;
        switch (layoutParams.alignmentVertical) {
            case LayoutParams.ALIGNMENT_TOP:
                childTop = layoutParams.offsetVertical * gridPitch;
                break;
            case LayoutParams.ALIGNMENT_BOTTOM:
                childTop = (h - layoutParams.offsetVertical - layoutParams.height) * gridPitch;
                break;
            case LayoutParams.ALIGNMENT_CENTER:
                childTop = (h / 2 + layoutParams.offsetVertical) * gridPitch;
                break;
            default:
                throw new RuntimeException("Unknown vertical alignment type "+ layoutParams.alignmentVertical);
        }

        childTop += paddingTop;
        return childTop;
    }

    @Override
    public ViewGroup.LayoutParams generateLayoutParams(AttributeSet attrs) {
        return new LayoutParams(getContext(), attrs);
    }

    @Override
    protected ViewGroup.LayoutParams generateDefaultLayoutParams() {
        return new LayoutParams(6, 6);
    }

    @Override
    protected ViewGroup.LayoutParams generateLayoutParams(ViewGroup.LayoutParams p) {
        return new LayoutParams(p);
    }

    @Override
    public WindowInsets onApplyWindowInsets(WindowInsets insets) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            DisplayCutout cutout = insets.getDisplayCutout();
            if (cutout != null) {
                setPadding(cutout.getSafeInsetLeft(), cutout.getSafeInsetTop(),
                        cutout.getSafeInsetRight(), cutout.getSafeInsetBottom());
            } else {
                setPadding(0, 0, 0, 0);
            }
        }
        return insets;
    }

    @Override
    protected void onLayout(boolean changed, int l, int t, int r, int b) {
        movementPad.layout(this);
        int w = Math.max(0, r - l - getPaddingLeft() - getPaddingRight());
        int h = Math.max(0, b - t - getPaddingTop() - getPaddingBottom());
        paddingLeft = getPaddingLeft() + (w % gridPitch) / 2;
        paddingTop = getPaddingTop() + (h % gridPitch) / 2;
        int wScaled = w / gridPitch;
        int hScaled = h / gridPitch;
        invalidate();
        for(int i = 0; i < getChildCount(); i++) {
            layoutChild(getChildAt(i), wScaled, hScaled);
        }
    }

    protected void onRemoveAllViews() {

    }

    public void setGridPitch(float gridPitchDp) {
        this.gridPitchDp = Math.max(1, gridPitchDp);
        gridPitch = Math.max(1, (int) TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP,
                this.gridPitchDp, getResources().getDisplayMetrics()));
    }

    public final int getAutoRunDistancePercent() {
        return movementPad.distance();
    }

    public final void setAutoRunDistancePercent(int percent) {
        movementPad.setDistance(percent);
        invalidate();
    }

    public static class LayoutParams extends ViewGroup.LayoutParams {
        public static final int ALIGNMENT_LEFT = 0;
        public static final int ALIGNMENT_TOP = 1;
        public static final int ALIGNMENT_RIGHT = 2;
        public static final int ALIGNMENT_BOTTOM = 3;
        public static final int ALIGNMENT_CENTER = 4;
        public int alignmentHorizontal = ALIGNMENT_LEFT;
        public int alignmentVertical = ALIGNMENT_TOP;
        public int offsetHorizontal;
        public int offsetVertical;
        public LayoutParams(int width, int height) {
            super(width, height);
        }

        public LayoutParams(ViewGroup.LayoutParams source) {
            super(source);
        }

        public LayoutParams(LoadableButtonLayout.LayoutParams source) {
            super(source);
            alignmentHorizontal = source.alignmentHorizontal;
            alignmentVertical = source.alignmentVertical;
            offsetHorizontal = source.offsetHorizontal;
            offsetVertical = source.offsetVertical;
        }

        boolean hasValidAlignment() {
            return (alignmentHorizontal == ALIGNMENT_LEFT || alignmentHorizontal == ALIGNMENT_RIGHT
                    || alignmentHorizontal == ALIGNMENT_CENTER)
                    && (alignmentVertical == ALIGNMENT_TOP || alignmentVertical == ALIGNMENT_BOTTOM
                    || alignmentVertical == ALIGNMENT_CENTER);
        }

        public LayoutParams(Context c, AttributeSet attrs) {
            super(c, attrs);
            TypedArray typedArray = c.obtainStyledAttributes(attrs, R.styleable.ControlGridLayout_LayoutParams);
            try {
                alignmentHorizontal = typedArray.getInt(R.styleable.ControlGridLayout_LayoutParams_alignmentHorizontal, ALIGNMENT_LEFT);
                alignmentVertical = typedArray.getInt(R.styleable.ControlGridLayout_LayoutParams_alignmentVertical, ALIGNMENT_TOP);
                offsetHorizontal = typedArray.getInt(R.styleable.ControlGridLayout_LayoutParams_offsetHorizontal, 0);
                offsetVertical = typedArray.getInt(R.styleable.ControlGridLayout_LayoutParams_offsetVertical, 0);
            } finally {
                typedArray.recycle();
            }
        }
    }
}
