package git.artdeell.dnbootstrap;

import static android.window.OnBackInvokedDispatcher.PRIORITY_DEFAULT;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.app.ActivityManager;
import android.content.ActivityNotFoundException;
import android.content.Intent;
import android.net.Uri;
import android.provider.DocumentsContract;
import android.system.Os;
import android.content.Context;
import android.graphics.Point;
import android.graphics.Rect;
import android.os.Build;
import android.os.Bundle;
import android.os.Debug;
import android.os.Process;
import android.os.SystemClock;
import android.view.Display;
import android.view.LayoutInflater;
import android.view.SurfaceView;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.widget.Toast;

import androidx.annotation.RequiresApi;

import java.io.File;
import java.io.IOException;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.ScheduledFuture;
import java.util.concurrent.TimeUnit;

import git.artdeell.dnbootstrap.assets.AppDirs;
import git.artdeell.dnbootstrap.glfw.GLFW;
import git.artdeell.dnbootstrap.glfw.KeyCodes;
import git.artdeell.dnbootstrap.input.ControlLayout;
import git.artdeell.dnbootstrap.input.SoftInputCallback;
import git.artdeell.dnbootstrap.input.TouchCharInput;
import git.artdeell.dnbootstrap.input.editor.ControlEditorLayout;
import git.artdeell.dnbootstrap.input.editor.LayoutEditorHost;
import git.artdeell.dnbootstrap.input.model.LayoutDescription;
import git.artdeell.dnbootstrap.utils.InsetUtils;
import git.artdeell.dnbootstrap.utils.DnbUtils;

public class MainActivity extends Activity implements SoftInputCallback, LayoutEditorHost {
    static {
        System.loadLibrary("dnbootstrap");
        System.loadLibrary("pojavexec");
    }

    private TouchCharInput touchCharInput;
    private ControlLayout controlLayout;
    private View layoutEditor;

    private static boolean isRunning = false;
    private static int closedWorlds;
    private boolean restarting;
    private final ScheduledExecutorService memoryWorker = Executors.newSingleThreadScheduledExecutor(
            work -> new Thread(work, "Game memory monitor"));
    private final Debug.MemoryInfo gameMemory = new Debug.MemoryInfo();
    private ScheduledFuture<?> memoryChecks;
    private volatile long memoryLimitKiB = 4800L * 1024;
    private volatile long emergencyLimitKiB = 5500L * 1024;
    private long nextTrim;
    private long nextEmergencySave;

    @SuppressLint("ClickableViewAccessibility")
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        setContentView(R.layout.activity_main);
        SurfaceView surfaceView = findViewById(R.id.surface_view);
        touchCharInput = findViewById(R.id.touch_char_input);
        controlLayout = findViewById(R.id.control_layout);
        InsetUtils.setInsetsMode(this, true, true);
        surfaceView.getHolder().addCallback(new NativeSurfaceListener());
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            registerOnBackInvoked();
        }
        updateDisplayProps();
        if(!isRunning) {
            isRunning = true;
            new Thread(this::kickstart).start();
        }
    }

    private void updateDisplayProps() {
        Display display = Build.VERSION.SDK_INT >= 30 ? getDisplay() : getWindowManager().getDefaultDisplay();
        if (display == null) return;
        Point size = new Point();
        if(Build.VERSION.SDK_INT >= 30) {
            WindowManager wm = (WindowManager) getSystemService(Context.WINDOW_SERVICE);
            Rect bounds = wm.getMaximumWindowMetrics().getBounds();
            size.set(bounds.width(), bounds.height());
        }else {
            display.getRealSize(size);
        }
        updateDisplayProperties(size.x, size.y, (int) display.getRefreshRate());
        ActivityManager manager = (ActivityManager) getSystemService(ACTIVITY_SERVICE);
        ActivityManager.MemoryInfo memory = new ActivityManager.MemoryInfo();
        manager.getMemoryInfo(memory);
        if (memory.totalMem > 0) {
            long deviceKiB = memory.totalMem / 1024;
            memoryLimitKiB = Math.min(4800L * 1024, deviceKiB * 3 / 4);
            emergencyLimitKiB = Math.min(5500L * 1024, deviceKiB * 9 / 10);
        }
        try {
            Os.setenv("VSMOBILE_WIDTH", Integer.toString(size.x), true);
            Os.setenv("VSMOBILE_HEIGHT", Integer.toString(size.y), true);
            Os.setenv("VSMOBILE_MEMORY", Long.toString(memory.totalMem), true);
            boolean lowRam = memory.totalMem > 0 && memory.totalMem <= 4L * 1024 * 1024 * 1024;
            Os.setenv("VSMOBILE_LOW_RAM", lowRam ? "1" : "0", true);
        } catch (android.system.ErrnoException error) {
            android.util.Log.w("VintageStory", "Couldn't set display and memory data", error);
        }
    }

    @Override
    public void requestSoftInput() {
        touchCharInput.requestKeyboard();
    }

    public void openGameTarget(String target) {
        try {
            Uri uri = Uri.parse(target);
            if (("https".equalsIgnoreCase(uri.getScheme()) || "http".equalsIgnoreCase(uri.getScheme()))
                    && uri.getHost() != null) {
                startActivity(new Intent(Intent.ACTION_VIEW, uri).addCategory(Intent.CATEGORY_BROWSABLE));
                return;
            }
            File home = new File(getFilesDir(), "home").getCanonicalFile();
            File directory = new File(target).getCanonicalFile();
            if (!directory.getPath().startsWith(home.getPath() + File.separator) || !directory.isDirectory()) {
                Toast.makeText(this, R.string.open_target_failed, Toast.LENGTH_SHORT).show();
                return;
            }
            Intent files = new Intent(Intent.ACTION_OPEN_DOCUMENT)
                    .addCategory(Intent.CATEGORY_OPENABLE).setType("*/*");
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                files.putExtra(DocumentsContract.EXTRA_INITIAL_URI, DocumentsContract.buildDocumentUri(
                        getString(R.string.storageProviderAuthorities), directory.getAbsolutePath()));
            }
            startActivity(files);
        } catch (ActivityNotFoundException | IOException error) {
            android.util.Log.w("VintageStory", "Could not open game link or folder", error);
            Toast.makeText(this, R.string.open_target_failed, Toast.LENGTH_SHORT).show();
        }
    }

    public void onGameWorldClosed() {
        if (++closedWorlds >= 2) {
            restartInMenu();
            return;
        }
        memoryWorker.execute(() -> {
            long pssKiB = Debug.getPss();
            if (pssKiB >= 3L * 1024 * 1024) runOnUiThread(this::restartInMenu);
        });
    }

    private void checkGameMemory() {
        if (!isWorldRunning()) return;
        long now = SystemClock.elapsedRealtime();
        Debug.getMemoryInfo(gameMemory);
        long pssKiB = gameMemory.getTotalPss();
        boolean trim = pssKiB >= memoryLimitKiB && now >= nextTrim;
        boolean save = pssKiB >= emergencyLimitKiB && now >= nextEmergencySave;
        if (!trim && !save) return;
        if (trim) nextTrim = now + 30_000;
        if (save) nextEmergencySave = now + 120_000;
        android.util.Log.i("VintageStory", "Game memory pressure: " + pssKiB + " KiB PSS");
        requestMemoryRelief(trim, save);
    }

    private void restartInMenu() {
        if (restarting || isFinishing() || !hasWindowFocus() || !controlLayout.isInMenu()) return;
        restarting = true;
        startActivity(new Intent(this, WorldRestartActivity.class)
                .putExtra(WorldRestartActivity.PREVIOUS_PID, Process.myPid()));
    }

    @RequiresApi(api = Build.VERSION_CODES.TIRAMISU)
    private void registerOnBackInvoked() {
        getOnBackInvokedDispatcher().registerOnBackInvokedCallback(PRIORITY_DEFAULT, this::onBackPressed);
    }

    @Override
    protected void onResume() {
        super.onResume();
        memoryChecks = memoryWorker.scheduleWithFixedDelay(this::checkGameMemory, 8, 8, TimeUnit.SECONDS);
    }

    @Override
    protected void onPause() {
        if (memoryChecks != null) memoryChecks.cancel(false);
        requestBackgroundSave();
        super.onPause();
    }

    @Override
    protected void onDestroy() {
        memoryWorker.shutdownNow();
        super.onDestroy();
    }

    @Override
    public void openLayoutEditor() {
        if (layoutEditor != null) return;
        LayoutDescription current = controlLayout.snapshotLayout();
        ViewGroup controlLayoutParent = (ViewGroup) controlLayout.getParent();
        controlLayoutParent.removeView(controlLayout);
        layoutEditor = LayoutInflater.from(this).inflate(R.layout.controls_editor, controlLayoutParent, false);
        ControlEditorLayout editorLayout = layoutEditor.findViewById(R.id.control_layout_editor);
        editorLayout.load(current);
        layoutEditor.findViewById(R.id.editor_add_button).setOnClickListener(v -> editorLayout.addButton());
        layoutEditor.findViewById(R.id.editor_done_button).setOnClickListener(v -> exitLayoutEditor());
        controlLayoutParent.addView(layoutEditor);
    }

    @Override
    public void exitLayoutEditor() {
        if(layoutEditor == null) return;
        ControlEditorLayout editor = layoutEditor.findViewById(R.id.control_layout_editor);
        LayoutDescription saved = editor.saveToDisk();
        if (saved == null) return;
        ViewGroup editorParent = (ViewGroup) layoutEditor.getParent();
        editorParent.removeView(layoutEditor);
        controlLayout.load(saved);
        editorParent.addView(controlLayout);
        layoutEditor = null;
    }


    public void kickstart() {
        try {
            DotnetStarter.kickstart(new AppDirs(getFilesDir()), new File(getApplicationInfo().nativeLibraryDir));
        }catch (Throwable t) {
            DnbUtils.showErrorDialog(this, t, true);
        }
    }

    @SuppressLint("GestureBackNavigation")
    @Override
    public void onBackPressed() {
        if (layoutEditor != null) {
            exitLayoutEditor();
            return;
        }
        GLFW.sendKeyEvent(KeyCodes.GLFW_KEY_ESCAPE, 1, 0);
        GLFW.sendKeyEvent(KeyCodes.GLFW_KEY_ESCAPE, 0, 0);
    }

    public static native int runDotnet(String dotnetRoot, String vsDir, String logPath, String entry);
    private static native void requestBackgroundSave();
    private static native boolean isWorldRunning();
    private static native void requestMemoryRelief(boolean trim, boolean save);
    public static native void updateDisplayProperties(int width, int height, int display_hz);
}
