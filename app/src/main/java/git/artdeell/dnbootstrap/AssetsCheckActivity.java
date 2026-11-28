package git.artdeell.dnbootstrap;

import android.content.Context;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.view.View;

import java.io.IOException;
import java.util.Arrays;
import android.widget.Button;
import android.widget.ProgressBar;
import android.widget.TextView;

import androidx.activity.result.ActivityResultLauncher;
import androidx.activity.result.contract.ActivityResultContracts;
import androidx.annotation.Nullable;
import androidx.appcompat.app.AppCompatActivity;

import git.artdeell.dnbootstrap.assets.AppDirs;
import git.artdeell.dnbootstrap.assets.AssetsExtractor;
import git.artdeell.dnbootstrap.assets.BundledGameUpdate;
import git.artdeell.dnbootstrap.io.IOUtil;

public class AssetsCheckActivity extends AppCompatActivity implements AssetsExtractor.ProgressCallback {
    private static AssetsExtractor extractorTask;
    private ProgressBar extractionProgress;
    private Button selectButton;
    private TextView assetsMessage;
    private ActivityResultLauncher<String> selectGameLauncher;
    @Override
    protected void onCreate(@Nullable Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        AppDirs appDirs = new AppDirs(getFilesDir());
        if (!needsPreparation(this, appDirs)) {
            exit();
            return;
        }
        setContentView(R.layout.activity_assets_check);
        extractionProgress = findViewById(R.id.extraction_progress);
        selectButton = findViewById(R.id.select_game_data_btn);
        assetsMessage = findViewById(R.id.assets_message);
        if(extractorTask != null) {
            connectExtractionTask();
        } else if (appDirs.isGameInstalled()) {
            startExtraction(null, false);
        } else if (hasEmbeddedGame()) {
            startExtraction(null, true);
        } else {
            selectGameLauncher = registerForActivityResult(new ActivityResultContracts.GetContent(), this::fullExtract);
            selectButton.setOnClickListener((v)-> selectGameLauncher.launch("*/*"));
        }
    }

    private void fullExtract(Uri gameUri) {
        if (gameUri == null) return;
        startExtraction(gameUri, false);
    }

    static boolean needsPreparation(Context context, AppDirs dirs) {
        if (!dirs.isFullyInstalled()) return true;
        try {
            return BundledGameUpdate.pendingRevision(context.getAssets(), dirs) != null;
        } catch (IOException error) {
            return true;
        }
    }

    private boolean hasEmbeddedGame() {
        try {
            String[] entries = getAssets().list("");
            return entries != null && Arrays.asList(entries).contains(AssetsExtractor.EMBEDDED_ARCHIVE);
        } catch (IOException failed) {
            return false;
        }
    }

    private void startExtraction(Uri gameUri, boolean embedded) {
        long size = gameUri == null ? -1 : IOUtil.getFileSize(getContentResolver(), gameUri);
        extractorTask = new AssetsExtractor(getApplicationContext(), gameUri, size, embedded);
        connectExtractionTask();
        new Thread(extractorTask, "Vintage Story installation").start();
    }

    private void connectExtractionTask() {
        assetsMessage.setText(R.string.extract_runtime);
        selectButton.setVisibility(View.GONE);
        extractionProgress.setIndeterminate(!extractorTask.progressAvailable());
        onProgressChanged();
        extractorTask.setCallback(this);
    }

    private void exit() {
        Intent intent = new Intent(this, MainActivity.class);
        startActivity(intent);
        finish();
        if(extractorTask != null) {
            extractorTask.setCallback(null);
            extractorTask = null;
        }
    }

    @Override
    public void onExtractionFailed(Exception error) {
        runOnUiThread(() -> {
            if (isFinishing() || isDestroyed()) return;
            extractorTask = null;
            assetsMessage.setText("Не удалось установить игру: " + error.getMessage());
            extractionProgress.setVisibility(View.GONE);
            selectButton.setVisibility(View.VISIBLE);
            selectButton.setOnClickListener(v -> recreate());
        });
    }

    @Override
    public void onProgressChanged() {
        runOnUiThread(()->{
            AssetsExtractor current = extractorTask;
            if (current == null || isFinishing() || isDestroyed()) return;
            extractionProgress.setProgress((int) (current.getProgress() * extractionProgress.getMax()));
            if (current.progressComplete()) exit();
        });
    }
}
