package git.artdeell.dnbootstrap.assets;

import android.content.Context;
import android.content.res.AssetManager;
import android.net.Uri;
import android.util.Log;

import org.apache.commons.io.FileUtils;

import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.lang.ref.WeakReference;
import java.util.concurrent.atomic.AtomicBoolean;

import git.artdeell.dnbootstrap.utils.DnbUtils;
import git.artdeell.dnbootstrap.io.IOUtil;
import git.artdeell.dnbootstrap.io.ReadCountInputStream;

public class AssetsExtractor implements Runnable, ReadCountInputStream.Callback {
    public static final String EMBEDDED_ARCHIVE = "game-payload.tgz";
    private final AtomicBoolean complete = new AtomicBoolean(false);
    private volatile long totalRead;
    private volatile Exception extractionError;
    private volatile WeakReference<ProgressCallback> callback;
    private final Context appContext;
    private final Uri gameUri;
    private final boolean embedded;
    private long totalSize;

    public AssetsExtractor(Context context, Uri gameUri, long gameSize, boolean embedded) {
        this.appContext = context;
        this.gameUri = gameUri;
        this.embedded = embedded;
        this.totalSize = gameSize;
    }

    public void setCallback(ProgressCallback activity) {
        this.callback = new WeakReference<>(activity);
        if (activity != null) callProgressCallback();
    }

    @Override
    public void run() {
        try {
            runCatching();
        }catch (Exception e) {
            Log.i("AssetsExtractor", "Extraction failed", e);
            extractionError = e;
            callProgressCallback();
        }
    }

    private void extractGame(AppDirs appDirs) throws IOException {
        try (InputStream inputStream = embedded ? appContext.getAssets().open(EMBEDDED_ARCHIVE)
                : appContext.getContentResolver().openInputStream(gameUri)) {
            if (inputStream == null) throw new IOException("Не удалось открыть выбранный файл.");
            InputStream fileInputStream = new ReadCountInputStream(inputStream, this);
            IOUtil.extractTarGzFile(fileInputStream, appDirs.vs);
            File game = new File(appDirs.vs, "vintagestory");
            File runtimeConfig = new File(game, "Vintagestory.runtimeconfig.json");
            if (!new File(game, "Vintagestory.dll").isFile() ||
                    !runtimeConfig.isFile() || !new File(game, "assets").isDirectory()) {
                throw new IOException("Нужен официальный архив Vintage Story для Linux.");
            }
            String runtimeJson = FileUtils.readFileToString(runtimeConfig, java.nio.charset.StandardCharsets.UTF_8);
            if (runtimeJson.contains("Microsoft.WindowsDesktop.App")) {
                throw new IOException("Выбран клиент Windows. Нужна сборка для Linux.");
            }
            IOUtil.markComponentInstalled(appDirs.vs);
        }
    }

    private void extractAppComponent(AssetManager assetManager, String assetName, File outDir) throws Exception {
        try(InputStream assetStream = assetManager.open(assetName)) {
            InputStream fileInputStream = new ReadCountInputStream(assetStream, this);
            IOUtil.extractTarGzFile(fileInputStream, outDir);
            IOUtil.markComponentInstalled(outDir);
        }
    }

    private void runCatching() throws Exception {
        AppDirs appDirs = new AppDirs(appContext.getFilesDir());
        AssetManager assetManager = appContext.getAssets();
        if (embedded || gameUri != null) FileUtils.deleteDirectory(appDirs.vs);
        if(totalSize != -1) totalSize += 22673999 + 1137044; // TODO remove hardcoded size
        if (embedded || gameUri != null) extractGame(appDirs);
        BundledGameUpdate.apply(assetManager, appDirs);
        if (!IOUtil.checkComponentInstalled(appDirs.runtime)) {
            FileUtils.deleteDirectory(appDirs.runtime);
            extractAppComponent(assetManager, "dotnet-runtime.tgz", appDirs.runtime);
        }
        if (!IOUtil.checkComponentInstalled(appDirs.fontconfig)) {
            FileUtils.deleteDirectory(appDirs.fontconfig);
            extractAppComponent(assetManager, "fontconfig.tgz", appDirs.fontconfig);
        }
        complete.set(true);
        callProgressCallback();
    }

    public double getProgress() {
        return (double) totalRead / totalSize;
    }

    public boolean progressAvailable() {
        return totalSize != -1;
    }

    public boolean progressComplete() {
        return complete.get();
    }

    @Override
    public void updateBytesRead(long bytesRead) {
        if(totalSize == -1) return;
        totalRead += bytesRead;
        callProgressCallback();
    }

    private void callProgressCallback() {
        ProgressCallback callback = DnbUtils.getWeakReference(this.callback);
        if (callback == null) return;
        Exception error = extractionError;
        if (error != null) callback.onExtractionFailed(error);
        else callback.onProgressChanged();
    }

    public interface ProgressCallback {
        void onProgressChanged();
        void onExtractionFailed(Exception error);
    }
}
