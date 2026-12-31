#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;

namespace CuiGuang.Config
{
    public interface ITableSet
    {
        void Validate();
    }

    // Poll on the game thread at a low frequency, for example once every second.
    public sealed class HotConfig<T> where T : class, ITableSet
    {
        private readonly string path;
        private string? accepted;
        public T? Current { get; private set; }
        public string? Error { get; private set; }
        public HotConfig(string file) { path = file; }

        public bool Poll()
        {
            try
            {
                string text = File.ReadAllText(path);
                Error = null;
                if (text == accepted) return false;
                var next = JsonSerializer.Deserialize<T>(text, new JsonSerializerOptions
                {
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
                }) ?? throw new FormatException("配置为空。");
                next.Validate();
                Current = next;
                accepted = text;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException)
            {
                Error = e.Message;
                return false;
            }
        }
    }
}
