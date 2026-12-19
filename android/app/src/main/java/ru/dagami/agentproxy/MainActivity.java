package ru.dagami.agentproxy;

import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.text.InputType;
import android.view.View;
import android.widget.AdapterView;
import android.widget.ArrayAdapter;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.Spinner;
import android.widget.TextView;

import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.RejectedExecutionException;

import ru.dagami.binding.mobile.Mobile;

public final class MainActivity extends Activity {
    private static final int DIRECT = 0, CUSTOM = 1, DAGAMI = 2;
    private static final String STATE_MODE = "state_mode";
    private static final String STATE_ADDRESS = "state_address";
    private static final String STATE_STATUS = "state_status";
    private static final String DEFAULT_STATUS = "Проверка выполняется в Dagami. Сеть других приложений работает как обычно.";

    private final ExecutorService worker = Executors.newSingleThreadExecutor();
    private SharedPreferences preferences;
    private Spinner mode;
    private EditText address, accessCode;
    private Button check, bind, bot;
    private CheckBox http2;
    private TextView status;

    private boolean ignoreNextModeSelection;
    private volatile boolean busy;
    private ConnectivityManager connectivityManager;
    private ConnectivityManager.NetworkCallback networkCallback;
    private boolean networkCallbackRegistered;

    @Override protected void onCreate(Bundle savedState) {
        super.onCreate(savedState);
        preferences = getSharedPreferences("connection", MODE_PRIVATE);
        ScrollView scroll = new ScrollView(this);
        LinearLayout content = new LinearLayout(this);
        int inset = Math.round(20 * getResources().getDisplayMetrics().density);
        content.setPadding(inset, inset, inset, inset);
        content.setOrientation(LinearLayout.VERTICAL);
        if (Build.VERSION.SDK_INT >= 30) {
            scroll.setOnApplyWindowInsetsListener((view, insets) -> {
                android.graphics.Insets bars = insets.getInsets(android.view.WindowInsets.Type.systemBars());
                content.setPadding(inset + bars.left, inset + bars.top, inset + bars.right, inset + bars.bottom);
                return insets;
            });
        }
        scroll.addView(content);
        setContentView(scroll);

        TextView title = new TextView(this);
        title.setText("Dagami Agent Proxy");
        title.setTextSize(26);
        content.addView(title);
        TextView description = new TextView(this);
        description.setText("Проверка маршрута для Android. Ключ нужен только для прокси Dagami.");
        content.addView(description);

        mode = new Spinner(this);
        ArrayAdapter<String> options = new ArrayAdapter<>(this, android.R.layout.simple_spinner_item,
                new String[]{"Прямое подключение", "Свой прокси", "Dagami по ключу"});
        options.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);
        mode.setAdapter(options);
        mode.setContentDescription("Источник прокси");
        content.addView(mode);

        address = privateField("HTTP, HTTPS, SOCKS4/4a, SOCKS5 или socks5s://");
        content.addView(address);
        accessCode = privateField("Ключ прокси из /key");
        content.addView(accessCode);
        http2 = new CheckBox(this);
        http2.setText("HTTP/2 для шлюза Dagami (экспериментально)");
        http2.setChecked(preferences.getBoolean("dagami_http2", false));
        http2.setOnCheckedChangeListener((view, checked) -> preferences.edit().putBoolean("dagami_http2", checked).apply());
        content.addView(http2);
        bind = button(content, "Добавить ключ прокси", this::redeemAccess);
        bot = button(content, "Открыть бота", () -> {
            try { startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse("https://t.me/bright26bot?start=dagamikey"))); }
            catch (android.content.ActivityNotFoundException ignored) { status.setText("Откройте @bright26bot в Telegram и отправьте /key."); }
        });
        check = button(content, "Проверить маршрут", this::checkRoute);
        status = new TextView(this);
        status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        status.setText(DEFAULT_STATUS);
        content.addView(status);

        int initialMode = savedState != null
                ? clampMode(savedState.getInt(STATE_MODE, preferences.getInt("mode", DIRECT)))
                : clampMode(preferences.getInt("mode", DIRECT));

        applyModeVisibility(initialMode);
        ignoreNextModeSelection = true;
        mode.setSelection(initialMode, false);
        mode.setOnItemSelectedListener(new AdapterView.OnItemSelectedListener() {
            @Override public void onItemSelected(AdapterView<?> parent, View item, int position, long id) {
                int normalized = clampMode(position);
                applyModeVisibility(normalized);
                if (ignoreNextModeSelection) {
                    ignoreNextModeSelection = false;
                    return;
                }
                preferences.edit().putInt("mode", normalized).apply();
            }
            @Override public void onNothingSelected(AdapterView<?> parent) { }
        });

        if (savedState != null) {
            restoreUiState(savedState);
        }
    }

    @Override protected void onSaveInstanceState(Bundle outState) {
        super.onSaveInstanceState(outState);
        if (mode != null) outState.putInt(STATE_MODE, clampMode(mode.getSelectedItemPosition()));
        if (address != null) outState.putString(STATE_ADDRESS, address.getText().toString());
        if (status != null) outState.putString(STATE_STATUS, status.getText().toString());
        // Never persist accessCode in instance state.
    }

    @Override protected void onRestoreInstanceState(Bundle savedState) {
        super.onRestoreInstanceState(savedState);
        restoreUiState(savedState);
    }

    private void restoreUiState(Bundle savedState) {
        if (savedState == null) return;
        int savedMode = clampMode(savedState.getInt(STATE_MODE, preferences.getInt("mode", DIRECT)));
        if (mode != null && mode.getSelectedItemPosition() != savedMode) {
            ignoreNextModeSelection = true;
            mode.setSelection(savedMode, false);
            applyModeVisibility(savedMode);
        }
        if (address != null && savedState.containsKey(STATE_ADDRESS)) {
            String savedAddress = savedState.getString(STATE_ADDRESS);
            address.setText(savedAddress == null ? "" : savedAddress);
        }
        if (status != null && savedState.containsKey(STATE_STATUS)) {
            String savedStatus = savedState.getString(STATE_STATUS);
            status.setText(savedStatus == null || savedStatus.isEmpty() ? DEFAULT_STATUS : savedStatus);
        }
    }

    @Override protected void onStart() {
        super.onStart();
        registerNetworkCallback();
    }

    @Override protected void onStop() {
        unregisterNetworkCallback();
        super.onStop();
    }

    private void registerNetworkCallback() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.N || networkCallbackRegistered) return;
        try {
            Object service = getSystemService(Context.CONNECTIVITY_SERVICE);
            if (!(service instanceof ConnectivityManager)) return;
            connectivityManager = (ConnectivityManager) service;
            networkCallback = new ConnectivityManager.NetworkCallback() {
                @Override public void onAvailable(Network network) {
                    postNetworkMessage("Сеть доступна. Можно повторить проверку маршрута.");
                }
                @Override public void onLost(Network network) {
                    postNetworkMessage("Соединение с сетью потеряно. Проверьте Wi-Fi или мобильные данные.");
                }
            };
            connectivityManager.registerDefaultNetworkCallback(networkCallback);
            networkCallbackRegistered = true;
        } catch (SecurityException | RuntimeException ignored) {
            networkCallbackRegistered = false;
            networkCallback = null;
        }
    }

    private void unregisterNetworkCallback() {
        if (!networkCallbackRegistered || connectivityManager == null || networkCallback == null) return;
        try {
            connectivityManager.unregisterNetworkCallback(networkCallback);
        } catch (RuntimeException ignored) {
            // System may already have released the callback on API variations.
        } finally {
            networkCallbackRegistered = false;
            networkCallback = null;
        }
    }

    private void postNetworkMessage(String message) {
        runOnUiThread(() -> {
            if (isFinishing() || isDestroyed() || busy || status == null) return;
            status.setText(message);
        });
    }

    private int clampMode(int value) {
        return Math.max(DIRECT, Math.min(DAGAMI, value));
    }

    private void applyModeVisibility(int position) {
        address.setVisibility(position == CUSTOM ? View.VISIBLE : View.GONE);
        int keyVisibility = position == DAGAMI ? View.VISIBLE : View.GONE;
        accessCode.setVisibility(keyVisibility);
        http2.setVisibility(keyVisibility);
        bind.setVisibility(keyVisibility);
        bot.setVisibility(keyVisibility);
    }

    private EditText privateField(String hint) {
        EditText field = new EditText(this);
        field.setHint(hint);
        field.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
        field.setSingleLine(true);
        field.setSaveEnabled(false);
        if (Build.VERSION.SDK_INT >= 26) field.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO);
        return field;
    }

    private Button button(LinearLayout content, String label, Runnable action) {
        Button button = new Button(this);
        button.setText(label);
        button.setOnClickListener(view -> action.run());
        content.addView(button);
        return button;
    }

    private void redeemAccess() {
        String code = accessCode.getText().toString().trim();
        if (code.isEmpty()) { status.setText("Введите ключ прокси из /key."); return; }
        accessCode.getText().clear();
        work("Привязываем устройство…", () -> {
            String endpoint = Mobile.redeemAccess(code, new KeystoreSigner(true));
            if (isFinishing() || isDestroyed()) {
                return "Операция отменена: экран закрыт.";
            }
            if (!preferences.edit().putString("dagami_endpoint", endpoint).commit()) {
                throw new IllegalStateException("Не удалось сохранить адрес шлюза. Повторите привязку.");
            }
            return "Доступ подтверждён. Нажмите «Проверить маршрут».";
        });
    }

    private void checkRoute() {
        int selected = mode.getSelectedItemPosition();
        String proxy = address.getText().toString();
        String endpoint = preferences.getString("dagami_endpoint", "");
        boolean useHTTP2 = http2.isChecked();
        if (selected == DAGAMI && endpoint.isEmpty()) { status.setText("Добавьте ключ прокси Dagami."); return; }
        work("Проверяем соединение…", () -> {
            long code;
            if (selected == DAGAMI) {
                KeystoreSigner signer = new KeystoreSigner(false);
                code = useHTTP2 ? Mobile.checkDagamiHTTP2(endpoint, signer) : Mobile.checkDagami(endpoint, signer);
            }
            else if (selected == CUSTOM) code = Mobile.checkCustom(proxy);
            else code = Mobile.checkDirect();
            return "Проверочный сервер ответил по HTTPS (HTTP " + code + "). Доступ к модели проверяется отдельно.";
        });
    }

    private interface Operation { String run() throws Exception; }

    private void setControlsEnabled(boolean enabled) {
        mode.setEnabled(enabled);
        check.setEnabled(enabled);
        bind.setEnabled(enabled);
        http2.setEnabled(enabled);
        address.setEnabled(enabled);
        accessCode.setEnabled(enabled);
    }

    private void work(String progress, Operation operation) {
        busy = true;
        setControlsEnabled(false);
        status.setText(progress);
        try {
            worker.execute(() -> {
                String result;
                try {
                    result = operation.run();
                } catch (Throwable failure) {
                    result = describeFailure(failure);
                }
                String message = result;
                runOnUiThread(() -> {
                    busy = false;
                    if (isFinishing() || isDestroyed()) return;
                    status.setText(message);
                    setControlsEnabled(true);
                });
            });
        } catch (RejectedExecutionException rejected) {
            busy = false;
            if (!isFinishing() && !isDestroyed()) {
                status.setText("Операция не запущена: экран закрывается.");
                setControlsEnabled(true);
            }
        }
    }

    private static String describeFailure(Throwable failure) {
        if (failure instanceof UnsatisfiedLinkError || failure instanceof NoClassDefFoundError) {
            return "Нативная библиотека Dagami не подключена в этой сборке.";
        }
        String message = failure == null ? null : failure.getMessage();
        return message == null || message.trim().isEmpty()
                ? "Не удалось завершить операцию."
                : message;
    }

    @Override protected void onDestroy() {
        unregisterNetworkCallback();
        try {
            Mobile.cancelActive();
        } catch (Throwable ignored) {
            // Native AAR may be absent in UI-only or preview builds.
        }
        worker.shutdownNow();
        super.onDestroy();
    }
}
