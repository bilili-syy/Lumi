package ink.pengfei.douyin.model;

import org.json.JSONArray;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.List;

/** 单条抖音评论或二级回复模型。 */
public class CommentItem {
    public String cid = "";
    public String text = "";
    public long createTimeMs;
    public long diggCount;
    public boolean userDigged;
    public boolean authorDigged;
    public boolean isAuthor;
    public boolean pinned;
    public String ipLabel = "";
    public String userUid = "";
    public String userSecUid = "";
    public String userName = "抖音用户";
    public String userAvatar = "";
    public String replyToUserName = "";
    public long replyTotal;
    public final List<CommentItem> inlineReplies = new ArrayList<>();

    public static CommentItem from(JSONObject o, String videoAuthorUid, String videoAuthorSecUid) {
        if (o == null) return null;
        CommentItem item = new CommentItem();
        item.cid = Aweme.optId(o, "cid");
        String body = o.optString("text", "").trim();
        JSONArray images = o.optJSONArray("image_list");
        JSONObject sticker = o.optJSONObject("sticker");
        if (images != null && images.length() > 0) {
            body = body.isEmpty() ? "[图片评论]" : (body + " [图片]");
        } else if (sticker != null && body.isEmpty()) {
            body = "[表情]";
        }
        if (body.isEmpty() && item.cid.isEmpty()) return null;
        if (body.isEmpty()) body = "[表情]";
        item.text = body;

        long rawTime = o.optLong("create_time", 0L);
        if (rawTime > 0L && rawTime < 100000000000L) rawTime *= 1000L;
        item.createTimeMs = rawTime;
        item.diggCount = Math.max(0L, o.optLong("digg_count", 0L));
        item.userDigged = o.optInt("user_digged", 0) == 1 || o.optBoolean("user_digged", false);
        item.authorDigged = o.optInt("is_author_digged", 0) == 1 || o.optBoolean("is_author_digged", false);
        item.pinned = o.optInt("stick_position", 0) > 0;

        String rawIp = o.optString("ip_label", "").trim();
        if (rawIp.startsWith("IP属地：")) rawIp = rawIp.substring(5).trim();
        else if (rawIp.startsWith("IP属地:")) rawIp = rawIp.substring(5).trim();
        item.ipLabel = rawIp;

        JSONObject user = o.optJSONObject("user");
        if (user != null) {
            item.userUid = Aweme.optId(user, "uid");
            item.userSecUid = user.optString("sec_uid", "");
            String nick = user.optString("nickname", "").trim();
            if (!nick.isEmpty()) item.userName = nick;
            item.userAvatar = Aweme.firstUrl(user.optJSONObject("avatar_thumb"));
            if (item.userAvatar.isEmpty()) {
                item.userAvatar = Aweme.firstUrl(user.optJSONObject("avatar_medium"));
            }
        }

        String labelText = o.optString("label_text", "").trim();
        int labelType = o.optInt("label_type", 0);
        item.isAuthor = "作者".equals(labelText)
                || labelType == 1
                || (videoAuthorUid != null && !videoAuthorUid.isEmpty() && videoAuthorUid.equals(item.userUid))
                || (videoAuthorSecUid != null && !videoAuthorSecUid.isEmpty() && videoAuthorSecUid.equals(item.userSecUid));

        String replyToReplyId = Aweme.optId(o, "reply_to_reply_id");
        String replyToName = o.optString("reply_to_username", "").trim();
        if (!replyToName.isEmpty() && !replyToReplyId.isEmpty() && !"0".equals(replyToReplyId)) {
            item.replyToUserName = replyToName;
        }

        item.replyTotal = Math.max(0L, o.optLong("reply_comment_total", 0L));
        JSONArray sub = o.optJSONArray("reply_comment");
        if (sub != null) {
            for (int i = 0; i < sub.length(); i++) {
                CommentItem child = from(sub.optJSONObject(i), videoAuthorUid, videoAuthorSecUid);
                if (child != null) item.inlineReplies.add(child);
            }
            if (item.inlineReplies.size() > item.replyTotal) {
                item.replyTotal = item.inlineReplies.size();
            }
        }
        return item;
    }
}
