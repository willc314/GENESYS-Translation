#nullable disable
using System.Collections.Generic;
using System.Globalization;

namespace Pentateuch.Absyn.Serialization
{
    /// <summary>
    /// Convenience reads over the object model Json.Read returns, so a caller does
    /// not repeat the same casts at every field.
    /// </summary>
    public static class JsonRead
    {
        public static Dictionary<string, object> Map(object value)
        {
            return value as Dictionary<string, object>;
        }

        public static object Get(Dictionary<string, object> map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) ? value : null;
        }

        public static string Text(Dictionary<string, object> map, string key)
        {
            return Get(map, key) as string;
        }

        public static int? Int(Dictionary<string, object> map, string key)
        {
            var value = Get(map, key);
            if (value is int) return (int)value;
            if (value is long) return (int)(long)value;
            if (value is double) return (int)(double)value;
            var text = value as string;
            int parsed;
            if (text != null && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                return parsed;
            return null;
        }

        public static bool Flag(Dictionary<string, object> map, string key)
        {
            var value = Get(map, key);
            return value is bool && (bool)value;
        }

        /// <summary>
        /// The members of an array. An absent array reads as an empty one, anything
        /// else that is not an array is refused.
        /// </summary>
        public static List<object> List(object value)
        {
            if (value == null) return new List<object>();
            var list = value as List<object>;
            if (list == null) throw new JsonException("expected an array");
            return list;
        }

        public static List<object> Items(object value)
        {
            return value as List<object>;
        }
    }
}
