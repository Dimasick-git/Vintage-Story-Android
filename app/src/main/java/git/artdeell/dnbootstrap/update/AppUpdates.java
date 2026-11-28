package git.artdeell.dnbootstrap.update;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.app.DownloadManager;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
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
    public static final String OPEN_UPDATE = "git.artdeell.dnbootstrap.action.DOWNLOAD_UPDATE";
    private static final int NOTIFICATION_PERMISSION = 8401;
    private static final long CHECK_INTERVAL_MS = 30 * 60 * 1000L;
    private final Activity activity;
    private final BooleanSupplier mainMenuVisible;
    private final SharedPreferences settings;
    private final ExecutorService worker = Executors.newSingleThreadExecutor();
    private long lastCheck = -CHECK_INTERVAL_MS;
    private boolean checking;
    private boolean manualCheck;
    private boolean downloadOnCheck;
    private boolean queuingDownload;
    private GitHubRelease available;
    private String displayedVersion;
    private AlertDialog offer;

    public AppUpdates(Activity activity, BooleanSupplier mainMenuVisible) {
        this.activity = activity;
        this.mainMenuVisible = mainMenuVisible;
        settings = UpdateNotifications.settings(activity);
    }

    public void onMenuShown() {
        if (activity.hasWindowFocus() && mainMenuVisible.getAsBoolean()) {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU
                    && activity.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
                    && !settings.getBoolean("notification-permission-requested", false)) {
                settings.edit().putBoolean("notification-permission-requested", true).apply();
                activity.requestPermissions(new String[] { Manifest.permission.POST_NOTIFICATIONS }, NOTIFICATION_PERMISSION);
            }
            UpdateCheckJob.schedule(activity);
        }
        check(false);
    }

    public void onPermissionResult(int requestCode) {
        if (requestCode != NOTIFICATION_PERMISSION) return;
        UpdateCheckJob.schedule(activity);
        if (available != null && !queuingDownload) UpdateNotifications.publish(activity, available);
    }

    public void openNotification(Intent intent) {
        if (!OPEN_UPDATE.equals(intent.getAction())) return;
        intent.setAction(null);
        if (offer != null) offer.dismiss();
        if (available != null) {
            download(available);
        } else {
            downloadOnCheck = true;
            check(false);
        }
    }

    public void check(boolean manual) {
        manualCheck |= manual;
        if (checking) return;
        long now = SystemClock.elapsedRealtime();
        if (!manual && !downloadOnCheck && now - lastCheck < CHECK_INTERVAL_MS) {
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
        boolean requested = downloadOnCheck;
        downloadOnCheck = false;
        if (update == null) {
            if (!failed) {
                available = null;
                UpdateNotifications.cancel(activity);
            }
            if (requested || manualCheck && activity.hasWindowFocus())
                toast(failed ? R.string.update_check_failed : R.string.update_current);
            manualCheck = false;
            return;
        }
        available = update;
        if (requested) {
            manualCheck = false;
            download(update);
            return;
        }
        if (!queuingDownload) UpdateNotifications.publish(activity, update);
        showAvailable();
    }

    public void showAvailable() {
        if (available == null || offer != null || queuingDownload || activity.isFinishing()
                || activity.isDestroyed() || !activity.hasWindowFocus()) return;
        GitHubRelease update = available;
        if (!manualCheck && (!mainMenuVisible.getAsBoolean() || update.version.equals(displayedVersion)
                || !UpdateNotifications.offerAutomatically(activity, update.version))) return;
        manualCheck = false;
        displayedVersion = update.version;
        offer = new AlertDialog.Builder(activity)
                .setTitle(activity.getString(R.string.update_title, update.version))
                .setMessage(activity.getString(R.string.update_message, Formatter.formatShortFileSize(activity, update.bytes)))
                .setNegativeButton(R.string.update_decline, (dialog, which) -> UpdateNotifications.decline(activity, update.version))
                .setPositiveButton(R.string.update_download, (dialog, which) -> download(update))
                .create();
        offer.setCanceledOnTouchOutside(false);
        offer.setOnDismissListener(dialog -> offer = null);
        offer.show();
    }

    private void download(GitHubRelease update) {
        if (queuingDownload) return;
        queuingDownload = true;
        displayedVersion = update.version;
        UpdateNotifications.cancel(activity);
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
                                finishDownloadRequest(status == DownloadManager.STATUS_SUCCESSFUL
                                        ? R.string.update_download_finished : R.string.update_download_started);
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
                finishDownloadRequest(R.string.update_download_started);
            } catch (RuntimeException error) {
                Log.w("VintageStory", "Could not queue the update APK", error);
                finishDownloadRequest(R.string.update_download_failed);
            }
        });
    }

    private void finishDownloadRequest(int message) {
        activity.runOnUiThread(() -> {
            queuingDownload = false;
            toast(message);
        });
    }

    private void toast(int message) {
        if (!activity.isDestroyed()) Toast.makeText(activity, message, Toast.LENGTH_LONG).show();
    }

    public void close() {
        if (offer != null) offer.dismiss();
        worker.shutdownNow();
    }
}
