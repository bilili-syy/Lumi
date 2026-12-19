package ink.pengfei.douyin;

import android.content.Context;
import android.content.SharedPreferences;
import ink.pengfei.douyin.model.UserProfile;

/**
 * Minimal headless shim replacing the Android TV Application subclass from douyin-tv
 * so upstream net/ and model/ classes compile cleanly inside Unity Android without TV UI dependencies.
 */
public final class App {
    private static volatile App instance;
    private final Context appContext;
    private final StoreShim storeShim;
    private final AccountsShim accountsShim;

    private App(Context ctx) {
        this.appContext = ctx.getApplicationContext();
        this.storeShim = new StoreShim(this.appContext);
        this.accountsShim = new AccountsShim();
    }

    public static void init(Context ctx) {
        if (ctx == null) return;
        if (instance == null) {
            synchronized (App.class) {
                if (instance == null) {
                    instance = new App(ctx);
                }
            }
        }
    }

    public static App get() {
        return instance;
    }

    public Object getSystemService(String name) {
        return appContext != null ? appContext.getSystemService(name) : null;
    }

    public StoreShim store() {
        return storeShim;
    }

    public AccountsShim accounts() {
        return accountsShim;
    }

    public static final class StoreShim {
        private final SharedPreferences prefs;

        StoreShim(Context ctx) {
            this.prefs = ctx.getSharedPreferences("photonvr_douyin_store", Context.MODE_PRIVATE);
        }

        public int feedMaxAgeDays() {
            return prefs.getInt("feed_max_age_days", 0);
        }

        public void clearRecent() {
            prefs.edit().remove("recent_ids").apply();
        }

        public void setAccountName(String name) {
            prefs.edit().putString("account_name", name == null ? "" : name).apply();
        }

        public String getAccountName() {
            return prefs.getString("account_name", "");
        }

        public void setAccountAvatar(String avatar) {
            prefs.edit().putString("account_avatar", avatar == null ? "" : avatar).apply();
        }
    }

    public static final class AccountsShim {
        public void updateActiveProfile(UserProfile profile) {
            // Single-account personal VR session; persisted via StoreShim
        }
    }
}
