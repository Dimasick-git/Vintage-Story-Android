package git.artdeell.dnbootstrap.update;

import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;

import java.io.IOException;
import java.io.InputStreamReader;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

final class GitHubRelease {
    static final String REPOSITORY = "Dimasick-git/Vintage-Story-Android";
    private static final String API = "https://api.github.com/repos/" + REPOSITORY + "/releases/latest";
    private static final Pattern TAG = Pattern.compile("v((?:0|[1-9][0-9]{0,4})\\.(?:0|[1-9][0-9]{0,4})\\.(?:0|[1-9][0-9]{0,4}))");
    final String version;
    final String name;
    final String url;
    final long bytes;

    private GitHubRelease(String version, String name, String url, long bytes) {
        this.version = version;
        this.name = name;
        this.url = url;
        this.bytes = bytes;
    }

    static GitHubRelease check(String installedVersion) throws IOException {
        HttpURLConnection request = (HttpURLConnection) new URL(API).openConnection();
        request.setConnectTimeout(8000);
        request.setReadTimeout(8000);
        request.setInstanceFollowRedirects(false);
        request.setRequestProperty("Accept", "application/vnd.github+json");
        request.setRequestProperty("User-Agent", "Vintage-Story-Android/" + installedVersion);
        try {
            if (request.getResponseCode() != HttpURLConnection.HTTP_OK) {
                throw new IOException("GitHub Releases HTTP " + request.getResponseCode());
            }
            try (InputStreamReader input = new InputStreamReader(request.getInputStream(), StandardCharsets.UTF_8)) {
                return parse(JsonParser.parseReader(input).getAsJsonObject(), installedVersion);
            }
        } finally {
            request.disconnect();
        }
    }

    static GitHubRelease parse(JsonObject release, String installedVersion) throws IOException {
        String tag = release.get("tag_name").getAsString();
        Matcher latest = TAG.matcher(tag);
        Matcher installed = TAG.matcher("v" + installedVersion);
        if (!latest.matches() || !installed.matches() || release.get("draft").getAsBoolean()
                || release.get("prerelease").getAsBoolean()) return null;
        String version = latest.group(1);
        String[] current = installedVersion.split("\\.");
        String[] offered = version.split("\\.");
        int comparison = 0;
        for (int i = 0; i < current.length && comparison == 0; i++) {
            comparison = Integer.compare(Integer.parseInt(offered[i]), Integer.parseInt(current[i]));
        }
        if (comparison <= 0) return null;

        String name = "Vintage-story_" + version + "-update.apk";
        String url = "https://github.com/" + REPOSITORY + "/releases/download/" + tag + "/" + name;
        for (JsonElement element : release.getAsJsonArray("assets")) {
            JsonObject asset = element.getAsJsonObject();
            if (!name.equals(asset.get("name").getAsString())) continue;
            if (!"uploaded".equals(asset.get("state").getAsString())
                    || !url.equals(asset.get("browser_download_url").getAsString())) continue;
            long size = asset.get("size").getAsLong();
            if (size > 0) return new GitHubRelease(version, name, url, size);
        }
        throw new IOException("Release is missing its update APK");
    }
}
