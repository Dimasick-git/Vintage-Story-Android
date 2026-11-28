package git.artdeell.dnbootstrap.update;

import android.app.Activity;
import android.app.AlertDialog;
import android.app.DownloadManager;
import android.content.SharedPreferences;
import android.database.Cursor;
import android.net.Uri;
import android.os.Build;
import android.os.Environment;
import android.os.SystemClock;
import android.text.format.Formatter;
import android.util.Log;
import android.widget.Toast;

import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.function.BooleanSupplier;

import git.artdeell.dnbootstrap.R;

public final class AppUpdates {
    public static final String CHECK_LINK = "vintagestory://updates";
    private static final long CHECK_INTERVAL_MS = 30 * 60 * 1000L;
    private final Activity activity;
    private final BooleanSupplier mainMenuVisible;
    private final SharedPreferences settings;
    private final ExecutorService worker = Executors.newSingleThreadExecutor();
    private long lastCheck = -CHECK_INTERVAL_MS;
    private boolean checking;
    private boolean manualCheck;
    private GitHubRelease available;
    private String displayedVersion;

    public AppUpdates(Activity activity, BooleanSupplier mainMenuVisible) {
        this.activity = activity;
        this.mainMenuVisible = mainMenuVisible;
        settings = activity.getSharedPreferences("app-updates", Activity.MODE_PRIVATE);
    }

    public void check(boolean manual) {
        manualCheck |= manual;
        if (checking) return;
        long now = SystemClock.elapsedRealtime();
        if (!manual && now - lastCheck < CHECK_INTERVAL_MS) {
            showAvailable();
            return;
        }
        lastCheck = now;
        checking = true;
        worker.execute(() -> {
            GitHubRelease update = null;
            boolean failed = false;
            try {
                String installed = activity.getPackageManager().getPackageInfo(activity.getPackageName(), 0).versionName;
                update = GitHubRelease.check(installed);
            } catch (Exception error) {
                failed = true;
                Log.w("VintageStory", "Could not check GitHub releases", error);
            }
            GitHubRelease result = update;
            boolean checkFailed = failed;
            activity.runOnUiThread(() -> completeCheck(result, checkFailed));
        });
    }

    private void completeCheck(GitHubRelease update, boolean failed) {
        checking = false;
        if (activity.isFinishing() || activity.isDestroyed()) return;
        if (update == null) {
            if (!failed) available = null;
            if (manualCheck && activity.hasWindowFocus())
                toast(failed ? R.string.update_check_failed : R.string.update_current);
            manualCheck = false;
            return;
        }
        available = update;
        showAvailable();
    }

    public void showAvailable() {
        if (available == null || activity.isFinishing() || activity.isDestroyed() || !activity.hasWindowFocus()) return;
        GitHubRelease update = available;
        if (!manualCheck && (!mainMenuVisible.getAsBoolean() || update.version.equals(displayedVersion))) return;
        manualCheck = false;
        displayedVersion = update.version;
        new AlertDialog.Builder(activity)
                .setTitle(activity.getString(R.string.update_title, update.version))
                .setMessage(activity.getString(R.string.update_message, Formatter.formatShortFileSize(activity, update.bytes)))
                .setNegativeButton(android.R.string.cancel, null)
                .setPositiveButton(R.string.update_download, (dialog, which) -> download(update))
                .show();
    }

    private void download(GitHubRelease update) {
        worker.execute(() -> {
            try {
                DownloadManager downloads = activity.getSystemService(DownloadManager.class);
                if (downloads == null) throw new IllegalStateException("Android Download Manager unavailable");
                long id = settings.getLong("id", -1);
                if (id != -1 && update.version.equals(settings.getString("version", null))) {
                    try (Cursor result = downloads.query(new DownloadManager.Query().setFilterById(id))) {
                        if (result != null && result.moveToFirst()) {
                            int status = result.getInt(result.getColumnIndexOrThrow(DownloadManager.COLUMN_STATUS));
                            if (status != DownloadManager.STATUS_FAILED) {
                                activity.runOnUiThread(() -> toast(status == DownloadManager.STATUS_SUCCESSFUL
                                        ? R.string.update_download_finished : R.string.update_download_started));
                                return;
                            }
                        }
                    }
                    downloads.remove(id);
                }
                DownloadManager.Request request = new DownloadManager.Request(Uri.parse(update.url))
                        .setTitle(update.name)
                        .setMimeType("application/vnd.android.package-archive")
                        .setNotificationVisibility(DownloadManager.Request.VISIBILITY_VISIBLE_NOTIFY_COMPLETED);
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    request.setDestinationInExternalPublicDir(Environment.DIRECTORY_DOWNLOADS, update.name);
                } else {
                    request.setDestinationInExternalFilesDir(activity, Environment.DIRECTORY_DOWNLOADS, update.name);
                }
                long job = downloads.enqueue(request);
                settings.edit().putLong("id", job).putString("version", update.version).apply();
                activity.runOnUiThread(() -> toast(R.string.update_download_started));
            } catch (RuntimeException error) {
                Log.w("VintageStory", "Could not queue the update APK", error);
                activity.runOnUiThread(() -> toast(R.string.update_download_failed));
            }
        });
    }

    private void toast(int message) {
        if (!activity.isDestroyed()) Toast.makeText(activity, message, Toast.LENGTH_LONG).show();
    }

    public void close() {
        worker.shutdownNow();
    }
}
