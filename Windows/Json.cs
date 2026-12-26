using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

/// Reads the JSON that services and CLIs write. A missing or unexpected field comes back as null.
static class Json {
    public static Dictionary<string, object> Read(string text) {
        try {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text) as Dictionary<string, object>;
        } catch (Exception) {
            return null;
        }
    }

    public static Dictionary<string, object> Object(this Dictionary<string, object> json, string name) =>
        json.Value(name) as Dictionary<string, object>;

    public static string Text(this Dictionary<string, object> json, string name) => json.Value(name) as string;

    public static object Value(this Dictionary<string, object> json, string name) =>
        json != null && json.TryGetValue(name, out var value) ? value : null;
}
