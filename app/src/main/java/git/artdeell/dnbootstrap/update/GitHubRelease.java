package git.artdeell.dnbootstrap.update;

import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;

import java.io.IOException;
import java.io.InputStreamReader;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLConnection;
import java.nio.charset.StandardCharsets;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

final class GitHubRelease {
    static final String REPOSITORY = "Dimasick-git/Vintage-Story-Android";
    private static final String API = "https://api.github.com/repos/" + REPOSITORY + "/releases/latest";
    private static final String RELEASES = "https://github.com/" + REPOSITORY + "/releases/";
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
        return check(installedVersion, URL::openConnection);
    }

    interface ConnectionFactory {
        URLConnection open(URL url) throws IOException;
    }

    static GitHubRelease check(String installedVersion, ConnectionFactory connection) throws IOException {
        HttpURLConnection request = prepare(API, installedVersion, connection);
        request.setRequestProperty("Accept", "application/vnd.github+json");
        try {
            int status = request.getResponseCode();
            if (status != HttpURLConnection.HTTP_FORBIDDEN && status != 429) {
                if (status != HttpURLConnection.HTTP_OK) throw new IOException("GitHub Releases HTTP " + status);
                try (InputStreamReader input = new InputStreamReader(request.getInputStream(), StandardCharsets.UTF_8)) {
                    return parse(JsonParser.parseReader(input).getAsJsonObject(), installedVersion);
                }
            }
        } finally {
            request.disconnect();
        }
        return checkPublicPage(installedVersion, connection);
    }

    private static HttpURLConnection prepare(String url, String installedVersion, ConnectionFactory connection) throws IOException {
        HttpURLConnection request = (HttpURLConnection) connection.open(new URL(url));
        request.setConnectTimeout(8000);
        request.setReadTimeout(8000);
        request.setInstanceFollowRedirects(false);
        request.setRequestProperty("User-Agent", "Vintage-Story-Android/" + installedVersion);
        return request;
    }

    private static GitHubRelease checkPublicPage(String installedVersion, ConnectionFactory connection) throws IOException {
        String tagPrefix = RELEASES + "tag/";
        String tag;
        HttpURLConnection latest = prepare(RELEASES + "latest", installedVersion, connection);
        try {
            int status = latest.getResponseCode();
            String redirect = latest.getHeaderField("Location");
            if (status != HttpURLConnection.HTTP_MOVED_TEMP || redirect == null || !redirect.startsWith(tagPrefix))
                throw new IOException("Unexpected GitHub latest release redirect (HTTP " + status + ")");
            tag = redirect.substring(tagPrefix.length());
        } finally {
            latest.disconnect();
        }
        String version = newerVersion(tag, installedVersion);
        if (version == null) return null;
        String name = updateName(version);
        String url = RELEASES + "download/" + tag + "/" + name;
        HttpURLConnection asset = prepare(url, installedVersion, connection);
        try {
            asset.setRequestMethod("HEAD");
            asset.setInstanceFollowRedirects(true);
            int status = asset.getResponseCode();
            long size = asset.getContentLengthLong();
            if (status != HttpURLConnection.HTTP_OK || size <= 0)
                throw new IOException("Could not verify GitHub update APK (HTTP " + status + ")");
            return new GitHubRelease(version, name, url, size);
        } finally {
            asset.disconnect();
        }
    }

    private static String newerVersion(String tag, String installedVersion) {
        Matcher latest = TAG.matcher(tag);
        Matcher installed = TAG.matcher("v" + installedVersion);
        if (!latest.matches() || !installed.matches()) return null;
        String version = latest.group(1);
        String[] current = installedVersion.split("\\.");
        String[] offered = version.split("\\.");
        int comparison = 0;
        for (int i = 0; i < current.length && comparison == 0; i++) {
            comparison = Integer.compare(Integer.parseInt(offered[i]), Integer.parseInt(current[i]));
        }
        return comparison > 0 ? version : null;
    }

    private static String updateName(String version) {
        return "Vintage-story_" + version + "-update.apk";
    }

    static GitHubRelease parse(JsonObject release, String installedVersion) throws IOException {
        if (release.get("draft").getAsBoolean() || release.get("prerelease").getAsBoolean()) return null;
        String tag = release.get("tag_name").getAsString();
        String version = newerVersion(tag, installedVersion);
        if (version == null) return null;
        String name = updateName(version);
        String url = RELEASES + "download/" + tag + "/" + name;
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
