package git.artdeell.dnbootstrap;

import android.app.Activity;
import android.app.ActivityManager;
import android.content.Intent;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.Process;
import android.os.SystemClock;

import java.util.List;

public final class WorldRestartActivity extends Activity {
    static final String PREVIOUS_PID = "previousGamePid";
    private final Handler handler = new Handler(Looper.getMainLooper());

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        int pid = getIntent().getIntExtra(PREVIOUS_PID, 0);
        if (isGameProcess(pid)) Process.killProcess(pid);
        launchWhenStopped(pid, SystemClock.uptimeMillis() + 2000);
    }

    private boolean isGameProcess(int pid) {
        if (pid <= 0 || pid == Process.myPid()) return false;
        ActivityManager manager = getSystemService(ActivityManager.class);
        List<ActivityManager.RunningAppProcessInfo> processes = manager.getRunningAppProcesses();
        if (processes == null) return false;
        for (ActivityManager.RunningAppProcessInfo process : processes) {
            if (process.pid == pid && getPackageName().equals(process.processName)) return true;
        }
        return false;
    }

    private void launchWhenStopped(int oldPid, long deadline) {
        if (isGameProcess(oldPid) && SystemClock.uptimeMillis() < deadline) {
            handler.postDelayed(() -> launchWhenStopped(oldPid, deadline), 50);
            return;
        }
        startActivity(new Intent(this, AssetsCheckActivity.class)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TASK));
    }

    @Override
    protected void onDestroy() {
        handler.removeCallbacksAndMessages(null);
        super.onDestroy();
    }
}
