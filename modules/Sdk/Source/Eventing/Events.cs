namespace AIO.Sdk.Eventing
{
    public static partial class Events
    {
        private static readonly Dictionary<string, List<Func<object, Task<object>>>> Named = [];

        public static void On(string key, Func<object, Task<object>> func)
        {
            if (!Named.TryGetValue(key, out var funcCollection))
            {
                funcCollection = Named[key] = [];
            }
            funcCollection.Add(func);
        }

        public static async Task<T> Dispatch<T>(string key, T data)
        {
            if (!Named.TryGetValue(key, out var coll))
            {
                return data;
            }
            foreach (var func in coll)
            {
                data = (T) await func(data!);
            }
            return data;
        }
    }
}