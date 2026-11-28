package git.artdeell.dnbootstrap.update;

import android.app.job.JobInfo;
import android.app.job.JobParameters;
import android.app.job.JobScheduler;
import android.app.job.JobService;
import android.content.ComponentName;
import android.content.Context;
import android.net.Network;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.util.Log;

import java.util.concurrent.TimeUnit;

public final class UpdateCheckJob extends JobService {
    private static final int JOB_ID = 8402;
    private Thread worker;

    static void schedule(Context context) {
        JobScheduler jobs = context.getSystemService(JobScheduler.class);
        if (jobs == null) return;
        if (!UpdateNotifications.enabled(context)) {
            if (jobs.getPendingJob(JOB_ID) != null) jobs.cancel(JOB_ID);
            return;
        }
        if (jobs.getPendingJob(JOB_ID) != null) return;
        jobs.schedule(new JobInfo.Builder(JOB_ID, new ComponentName(context, UpdateCheckJob.class))
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY)
                .setPeriodic(TimeUnit.HOURS.toMillis(6))
                .setPersisted(true)
                .build());
    }

    @Override
    public boolean onStartJob(JobParameters params) {
        if (!UpdateNotifications.enabled(this)) return false;
        worker = new Thread(() -> {
            GitHubRelease update = null;
            boolean checked = false;
            try {
                String installed = getPackageManager().getPackageInfo(getPackageName(), 0).versionName;
                Network network = Build.VERSION.SDK_INT >= Build.VERSION_CODES.P ? params.getNetwork() : null;
                update = network == null ? GitHubRelease.check(installed) : GitHubRelease.check(installed, network::openConnection);
                checked = true;
            } catch (Exception error) {
                Log.w("VintageStory", "Could not check for game updates in the background", error);
            }
            GitHubRelease result = update;
            boolean success = checked;
            Thread current = Thread.currentThread();
            new Handler(Looper.getMainLooper()).post(() -> {
                if (worker != current) return;
                worker = null;
                if (result != null) UpdateNotifications.publish(this, result);
                else if (success) UpdateNotifications.cancel(this);
                jobFinished(params, false);
            });
        }, "Game update check");
        worker.start();
        return true;
    }

    @Override
    public boolean onStopJob(JobParameters params) {
        if (worker != null) {
            worker.interrupt();
            worker = null;
        }
        return false;
    }
}
