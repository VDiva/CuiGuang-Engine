package com.cuiguang.game;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.graphics.Color;
import android.net.Uri;
import android.os.Bundle;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Toast;

import androidx.webkit.WebViewAssetLoader;

import java.io.ByteArrayInputStream;
import java.util.Collections;
import java.util.Locale;

public final class MainActivity extends Activity {
    private static final String HOST = "appassets.androidplatform.net";
    private WebView player;

    @Override
    @SuppressLint("SetJavaScriptEnabled")
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        player = new WebView(this);
        player.setBackgroundColor(Color.BLACK);
        WebSettings settings = player.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setDomStorageEnabled(true);
        settings.setAllowFileAccess(false);
        settings.setAllowContentAccess(false);
        settings.setMediaPlaybackRequiresUserGesture(false);
        settings.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        settings.setSupportZoom(false);

        WebViewAssetLoader assets = new WebViewAssetLoader.Builder()
                .setDomain(HOST)
                .addPathHandler("/", new WebViewAssetLoader.AssetsPathHandler(getApplicationContext()))
                .build();
        player.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                return !local(request.getUrl());
            }

            @Override
            public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest request) {
                Uri uri = request.getUrl();
                if (!local(uri) || !"GET".equals(request.getMethod())) return missing();
                WebResourceResponse response = assets.shouldInterceptRequest(uri);
                if (response == null || response.getData() == null) return missing();
                String path = uri.getPath().toLowerCase(Locale.ROOT);
                if (path.endsWith(".wasm")) response.setMimeType("application/wasm");
                else if (path.endsWith(".js") || path.endsWith(".mjs")) response.setMimeType("text/javascript");
                else if (path.endsWith(".json")) response.setMimeType("application/json");
                else if (path.endsWith(".cgdata")) response.setMimeType("application/octet-stream");
                else if (path.endsWith(".html")) response.setMimeType("text/html");
                response.setResponseHeaders(Collections.singletonMap("Cache-Control", "no-store"));
                return response;
            }

            @Override
            public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
                if (request.isForMainFrame()) {
                    Toast.makeText(MainActivity.this, error.getDescription(), Toast.LENGTH_LONG).show();
                }
            }
        });
        player.setWebChromeClient(new WebChromeClient());
        setContentView(player);
        player.requestFocus();
        player.loadUrl("https://" + HOST + "/index.html");
    }

    private static boolean local(Uri uri) {
        if (!"https".equals(uri.getScheme()) || !HOST.equals(uri.getAuthority())) return false;
        String path = uri.getPath();
        if (path == null || !path.startsWith("/") || path.contains("\\") || path.contains("\0")) return false;
        for (String part : path.substring(1).split("/", -1)) {
            if (part.isEmpty() || part.startsWith(".")) return false;
        }
        return true;
    }

    private static WebResourceResponse missing() {
        return new WebResourceResponse("text/plain", "UTF-8", 404, "Not Found",
                Collections.emptyMap(), new ByteArrayInputStream(new byte[0]));
    }

    @Override protected void onPause() {
        player.onPause();
        super.onPause();
    }

    @Override protected void onResume() {
        super.onResume();
        player.onResume();
    }

    @Override protected void onDestroy() {
        player.stopLoading();
        ((android.view.ViewGroup) player.getParent()).removeView(player);
        player.destroy();
        super.onDestroy();
    }
}
