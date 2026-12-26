package com.renkoff.simplylocalize;

import android.app.Activity;
import android.app.Fragment;
import android.content.ContentResolver;
import android.content.Intent;
import android.database.Cursor;
import android.net.Uri;
import android.os.Bundle;
import android.provider.OpenableColumns;
import java.io.InputStream;
import java.nio.ByteBuffer;
import java.nio.charset.CharacterCodingException;
import java.nio.charset.StandardCharsets;
import java.util.Locale;

// Use the framework fragment so either Unity activity can deliver the result without AndroidX.
@SuppressWarnings("deprecation")
public final class LanguagePackPicker extends Fragment {
    public interface Callback { void complete(int status, String message); }
    private static final String TAG = "SimplyLocalize.LanguagePackPicker";
    private Callback callback;
    private int limit;

    public static void open(final Activity activity, final Callback callback, final int limit) {
        activity.runOnUiThread(new Runnable() {
            @Override public void run() { attach(activity, callback, limit); }
        });
    }

    private static void attach(Activity activity, Callback callback, int limit) {
        try {
            if (activity.isFinishing() || activity.isDestroyed() || activity.getFragmentManager().findFragmentByTag(TAG) != null) {
                callback.complete(-1, "The file picker is unavailable or already open.");
                return;
            }
            LanguagePackPicker picker = new LanguagePackPicker();
            picker.callback = callback;
            picker.limit = limit;
            activity.getFragmentManager().beginTransaction().add(picker, TAG).commit();
        } catch (RuntimeException e) { callback.complete(-1, "Could not open the file picker."); }
    }

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        if (callback == null) { detachPicker(); return; } // Restored after process death.
        try {
            Intent intent = new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
                .setType("*/*").addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            startActivityForResult(intent, 1);
        } catch (RuntimeException e) { detachPicker().complete(-1, "No document picker is available."); }
    }

    private Callback detachPicker() {
        Callback pending = callback;
        callback = null;
        getFragmentManager().beginTransaction().remove(this).commitAllowingStateLoss();
        return pending;
    }

    @Override public void onDestroy() {
        if (callback != null) callback.complete(0, "");
        callback = null;
        super.onDestroy();
    }

    @Override public void onActivityResult(int request, int result, Intent data) {
        if (request != 1 || callback == null) return;
        final ContentResolver resolver = getActivity().getApplicationContext().getContentResolver();
        final Callback pending = detachPicker();
        if (result != Activity.RESULT_OK) { pending.complete(0, ""); return; }
        final Uri uri = data == null ? null : data.getData();
        if (uri == null || !"content".equals(uri.getScheme())) {
            pending.complete(-1, "Expected a selected document.");
            return;
        }
        final int maxBytes = limit;
        new Thread("LanguagePackReader") {
            @Override public void run() { read(resolver, uri, maxBytes, pending); }
        }.start();
    }

    private static void read(ContentResolver resolver, Uri uri, int maxBytes, Callback pending) {
        String text;
        try {
            String[] columns = { OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE };
            try (Cursor cursor = resolver.query(uri, columns, null, null, null)) {
                if (cursor == null || !cursor.moveToFirst() || cursor.isNull(0)
                    || !cursor.getString(0).toLowerCase(Locale.ROOT).endsWith(".slang.json")) {
                    pending.complete(-1, "Choose a .slang.json file.");
                    return;
                }
                if (!cursor.isNull(1) && cursor.getLong(1) > maxBytes) {
                    pending.complete(-1, "Language pack exceeds 2 MiB.");
                    return;
                }
            }
            try (InputStream stream = resolver.openInputStream(uri)) {
                byte[] bytes = new byte[maxBytes + 1];
                int size = 0, count;
                while (size <= maxBytes && (count = stream.read(bytes, size, bytes.length - size)) > 0) size += count;
                if (size > maxBytes) { pending.complete(-1, "Language pack exceeds 2 MiB."); return; }
                text = StandardCharsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(bytes, 0, size)).toString();
                if (text.indexOf('\0') >= 0) { pending.complete(-1, "Invalid JSON text."); return; }
            }
        } catch (CharacterCodingException e) { pending.complete(-1, "Expected valid UTF-8 text."); return; }
        catch (Exception e) { pending.complete(-1, "Could not read the selected document."); return; }
        pending.complete(1, text);
    }
}
