package git.artdeell.dnbootstrap.update;

import android.Manifest;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.graphics.BitmapFactory;
import android.os.Build;

import git.artdeell.dnbootstrap.MainActivity;
import git.artdeell.dnbootstrap.R;

final class UpdateNotifications {
    private static final int NOTIFICATION_ID = 1;
    private static final String CHANNEL = "game-updates";
    private static final String DECLINED = "declined-version";
    private static final String NOTIFIED = "notified-version";

    private UpdateNotifications() {}

    static SharedPreferences settings(Context context) {
        return context.getSharedPreferences("app-updates", Context.MODE_PRIVATE);
    }

    static boolean enabled(Context context) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU
                && context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                != PackageManager.PERMISSION_GRANTED) return false;
        NotificationManager manager = context.getSystemService(NotificationManager.class);
        if (manager == null || !manager.areNotificationsEnabled()) return false;
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            NotificationChannel channel = manager.getNotificationChannel(CHANNEL);
            return channel == null || channel.getImportance() != NotificationManager.IMPORTANCE_NONE;
        }
        return true;
    }

    static boolean offerAutomatically(Context context, String version) {
        SharedPreferences prefs = settings(context);
        return !version.equals(prefs.getString(DECLINED, null)) && !version.equals(prefs.getString("version", null));
    }

    static void decline(Context context, String version) {
        settings(context).edit().putString(DECLINED, version).apply();
        cancel(context);
    }

    static void publish(Context context, GitHubRelease update) {
        if (!enabled(context) || !offerAutomatically(context, update.version)) return;
        SharedPreferences prefs = settings(context);
        if (update.version.equals(prefs.getString(NOTIFIED, null))) return;

        NotificationManager manager = context.getSystemService(NotificationManager.class);
        if (manager == null) return;
        Notification.Builder notification;
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            manager.createNotificationChannel(new NotificationChannel(CHANNEL,
                    context.getText(R.string.update_channel), NotificationManager.IMPORTANCE_DEFAULT));
            notification = new Notification.Builder(context, CHANNEL);
        } else {
            notification = new Notification.Builder(context);
        }
        Intent launch = new Intent(context, MainActivity.class)
                .setAction(AppUpdates.OPEN_UPDATE)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
        PendingIntent tap = PendingIntent.getActivity(context, NOTIFICATION_ID, launch, PendingIntent.FLAG_IMMUTABLE);
        manager.notify(NOTIFICATION_ID, notification
                .setSmallIcon(R.drawable.ic_update_available)
                .setLargeIcon(BitmapFactory.decodeResource(context.getResources(), R.mipmap.ic_vintage_story_art))
                .setContentTitle(context.getText(R.string.update_notification_title))
                .setContentText(context.getString(R.string.update_notification_message, update.version))
                .setContentIntent(tap)
                .setAutoCancel(true)
                .build());
        prefs.edit().putString(NOTIFIED, update.version).apply();
    }

    static void cancel(Context context) {
        NotificationManager manager = context.getSystemService(NotificationManager.class);
        if (manager != null) manager.cancel(NOTIFICATION_ID);
    }
}
