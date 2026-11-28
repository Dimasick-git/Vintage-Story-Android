package git.artdeell.dnbootstrap.assets;

import android.content.res.AssetManager;
import android.util.AtomicFile;

import java.io.File;
import java.io.FileNotFoundException;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;

import org.apache.commons.io.IOUtils;
import org.json.JSONException;
import org.json.JSONObject;

public final class BundledGameUpdate {
    private static final String ASSET_DIR = "game-update/";
    private static final String REVISION = "revision.txt";
    private static final String[] FILES = {
        "VintagestoryAPI.dll",
        "VintagestoryLib.dll",
        "Lib/cairo-sharp.dll",
        "Lib/VintageHorizonProfiles.dll",
        "Mods/VSEssentials.dll",
        "Mods/VSSurvivalMod.dll",
        "assets/game/shaders/celestialobject.vsh",
        "assets/game/shaders/chunkliquid.fsh",
        "assets/game/shaders/chunkliquid.vsh",
        "assets/game/shaders/final.fsh",
        "assets/game/shaders/transparentcompose.fsh",
        "assets/survival/shaders/rift.vsh",
        "VintageAndroidHost.dll"
    };

    private BundledGameUpdate() {}

    public static byte[] pendingRevision(AssetManager assets, AppDirs dirs) throws IOException {
        File game = new File(dirs.vs, "vintagestory");
        if (!new File(game, "VintageAndroidHost.dll").isFile()) return null;
        byte[] bundled;
        try (InputStream revision = assets.open(ASSET_DIR + REVISION)) {
            bundled = IOUtils.toByteArray(revision);
        } catch (FileNotFoundException unavailable) {
            return null;
        }
        try {
            byte[] installed = marker(dirs).readFully();
            return Arrays.equals(installed, bundled) ? null : bundled;
        } catch (FileNotFoundException firstUpdate) {
            return bundled;
        }
    }

    public static void apply(AssetManager assets, AppDirs dirs) throws IOException {
        byte[] revision = pendingRevision(assets, dirs);
        if (revision == null) return;
        File game = new File(dirs.vs, "vintagestory");
        for (String path : FILES) {
            try (InputStream payload = assets.open(ASSET_DIR + path)) {
                write(new AtomicFile(new File(game, path)), output -> IOUtils.copy(payload, output));
            }
        }
        String nextRevision = new String(revision, StandardCharsets.UTF_8).trim();
        if (supportsLargerUi(nextRevision) && !alreadyEnlargedUi(dirs)) {
            enlargeExistingGameUi(dirs, "clientsettings.json");
            enlargeExistingGameUi(dirs, "fplayclientsettings.json");
        }
        write(marker(dirs), output -> output.write(revision));
    }

    private static boolean alreadyEnlargedUi(AppDirs dirs) throws IOException {
        try {
            String previousRevision = new String(marker(dirs).readFully(), StandardCharsets.UTF_8).trim();
            return supportsLargerUi(previousRevision);
        } catch (FileNotFoundException firstInstall) {
            return false;
        }
    }

    private static boolean supportsLargerUi(String revision) {
        return revision.matches("(?:[5-9]|[1-9][0-9]+)[a-z]*");
    }

    private static void enlargeExistingGameUi(AppDirs dirs, String filename) throws IOException {
        AtomicFile file = new AtomicFile(new File(dirs.base, "home/VintageStoryData/" + filename));
        try {
            JSONObject settings = new JSONObject(new String(file.readFully(), StandardCharsets.UTF_8));
            JSONObject floats = settings.optJSONObject("floatSettings");
            if (floats == null || !floats.has("guiScale") || settings.optBoolean("vsmobileLargerGui")) return;
            floats.put("guiScale", floats.getDouble("guiScale") * 1.2);
            settings.put("vsmobileLargerGui", true);
            byte[] data = settings.toString(2).getBytes(StandardCharsets.UTF_8);
            write(file, output -> output.write(data));
        } catch (FileNotFoundException newProfile) {
            // The game applies the new scale when it creates this profile.
        } catch (JSONException invalidSettings) {
            android.util.Log.w("VintageStory", "Could not migrate GUI scale in " + filename);
        }
    }

    private static AtomicFile marker(AppDirs dirs) {
        return new AtomicFile(new File(dirs.vs, ".android-release"));
    }

    private static void write(AtomicFile destination, WriteFile data) throws IOException {
        FileOutputStream output = destination.startWrite();
        try {
            data.write(output);
            output.getFD().sync();
            destination.finishWrite(output);
        } catch (IOException | RuntimeException error) {
            destination.failWrite(output);
            throw error;
        }
    }

    private interface WriteFile {
        void write(FileOutputStream output) throws IOException;
    }
}
