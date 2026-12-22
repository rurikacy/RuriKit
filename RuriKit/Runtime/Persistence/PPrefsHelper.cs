using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;

namespace RuriKit
{
    /// <summary>
    ///     提供基于 PlayerPrefs 的键值数据读写，并通过延迟冲刷减少磁盘写入次数。
    /// </summary>
    /// <remarks>
    ///     依赖 Newtonsoft.Json 包（package name：<c>com.unity.nuget.newtonsoft-json</c>）。
    ///     此类未在 RuriKit 内部引用，如不需要可删除。
    /// </remarks>
    public static class PPrefsHelper
    {
        private const float FLUSH_INTERVAL = 0.5f;
        private const float FULL_INTERVAL = 3f;

        private static readonly object _cacheLock = new();
        private static readonly Dictionary<string, (Type Type, string Value)> _cache = new();
        private static readonly HashSet<string> _testStorageKeys = new();
        private static bool _isDirty;
        private static TimerHandle _flushTimerHandle;
        private static TimerHandle _fullTimerHandle;

        static PPrefsHelper()
        {
            Application.quitting += Flush;
        }

        /// <summary>
        ///     供测试隔离 PlayerPrefs 键；为 <c>null</c> 时使用正式键名。
        /// </summary>
        internal static string KeyPrefixForTests { get; set; }

        // 测试可分别模拟写入内存和保存到磁盘失败。
        internal static Action<string, string> SetString = PlayerPrefs.SetString;
        internal static Action SavePrefs = PlayerPrefs.Save;

        /// <summary>
        ///     读取并反序列化指定键对应的数据。
        /// </summary>
        /// <typeparam name="T">要读取的数据类型</typeparam>
        /// <param name="key">用于定位数据的键。不能为空、空字符串或仅包含空白字符。</param>
        /// <param name="defaultValue">数据不存在、读取失败或反序列化失败时返回的值</param>
        /// <returns>反序列化后的数据；读取失败时返回 <paramref name="defaultValue" />。</returns>
        /// <exception cref="ArgumentException"><paramref name="key" /> 为空、空字符串或仅包含空白字符。</exception>
        public static T Read<T>(string key, T defaultValue = default)
        {
            ValidateKey(key);

            string storageKey = GetStorageKey(key);
            if (!PlayerPrefs.HasKey(storageKey)) return defaultValue;

            Type type = typeof(T);

            try
            {
                if (type == typeof(int))
                {
                    return (T)(object)PlayerPrefs.GetInt(storageKey);
                }

                if (type == typeof(float))
                {
                    return (T)(object)PlayerPrefs.GetFloat(storageKey);
                }

                if (type == typeof(string))
                {
                    return (T)(object)PlayerPrefs.GetString(storageKey);
                }

                if (type == typeof(bool))
                {
                    return (T)(object)(PlayerPrefs.GetInt(storageKey) != 0);
                }

                string json = PlayerPrefs.GetString(storageKey);
                if (string.IsNullOrEmpty(json))
                {
                    return defaultValue;
                }

                T value = JsonConvert.DeserializeObject<T>(json);
                return value == null ? defaultValue : value;
            }
            catch (Exception)
            {
                return defaultValue;
            }
        }

        /// <summary>
        ///     序列化指定数据并写入 PlayerPrefs 内存注册表，在缓冲时间结束后持久化到磁盘。
        /// </summary>
        /// <typeparam name="T">要写入的数据类型</typeparam>
        /// <param name="key">用于定位数据的键。不能为空、空字符串或仅包含空白字符。</param>
        /// <param name="value">要序列化并持久化的数据</param>
        /// <exception cref="ArgumentException"><paramref name="key" /> 为空、空字符串或仅包含空白字符。</exception>
        public static void Write<T>(string key, T value)
        {
            if (!WriteValue(key, value)) return;

            _flushTimerHandle?.Remove();
            _flushTimerHandle = TimerManager.Instance.AddTimer(FLUSH_INTERVAL, OnFlushTimer, true);

            if (_fullTimerHandle is not { IsActive: true })
            {
                _fullTimerHandle = TimerManager.Instance.AddTimer(FULL_INTERVAL, OnFlushTimer, true);
            }
        }

        private static bool WriteValue<T>(string key, T value)
        {
            ValidateKey(key);

            Type type = typeof(T);
            string serialized = SerializeForCache(value, type);

            lock (_cacheLock)
            {
                if (_cache.TryGetValue(key, out var cached) && cached == (type, serialized)) return false;

                CommitToPlayerPrefs(GetStorageKey(key), value, type, serialized);
                _cache[key] = (type, serialized);
                _isDirty = true;
                return true;
            }
        }

        /// <summary>
        ///     检查指定键在 PlayerPrefs 中是否存在。
        /// </summary>
        /// <param name="key">要检查的键。不能为空、空字符串或仅包含空白字符。</param>
        /// <returns>键存在时返回 <c>true</c>，否则返回 <c>false</c>。</returns>
        /// <exception cref="ArgumentException"><paramref name="key" /> 为空、空字符串或仅包含空白字符。</exception>
        public static bool HasKey(string key)
        {
            ValidateKey(key);
            return PlayerPrefs.HasKey(GetStorageKey(key));
        }

        /// <summary>
        ///     尝试从 PlayerPrefs 及内存缓存中删除指定键，返回是否实际执行了删除。
        /// </summary>
        /// <param name="key">要删除的键。不能为空、空字符串或仅包含空白字符。</param>
        /// <returns>键存在并成功删除时返回 <c>true</c>，键原本就不存在时返回 <c>false</c>。</returns>
        /// <exception cref="ArgumentException"><paramref name="key" /> 为空、空字符串或仅包含空白字符。</exception>
        public static bool TryDeleteKey(string key)
        {
            if (!HasKey(key)) return false;
            DeleteKey(key);
            return true;
        }

        /// <summary>
        ///     从 PlayerPrefs 及内存缓存中删除指定键。
        /// </summary>
        /// <param name="key">要删除的键。不能为空、空字符串或仅包含空白字符。</param>
        /// <exception cref="ArgumentException"><paramref name="key" /> 为空、空字符串或仅包含空白字符。</exception>
        public static void DeleteKey(string key)
        {
            ValidateKey(key);
            string storageKey = GetStorageKey(key);
            bool deleted = PlayerPrefs.HasKey(storageKey);
            PlayerPrefs.DeleteKey(storageKey);
            _testStorageKeys.Remove(storageKey);

            lock (_cacheLock)
            {
                _cache.Remove(key);
                _isDirty |= deleted;
            }
            if (deleted && _flushTimerHandle is not { IsActive: true })
                _flushTimerHandle = TimerManager.Instance.AddTimer(FLUSH_INTERVAL, OnFlushTimer, true);
        }

        /// <summary>
        ///     删除 PlayerPrefs 中的所有键及内存缓存，并停止所有缓冲计时器。
        /// </summary>
        public static void DeleteAll()
        {
            if (KeyPrefixForTests == null)
            {
                PlayerPrefs.DeleteAll();
            }
            else
            {
                foreach (string storageKey in _testStorageKeys)
                {
                    PlayerPrefs.DeleteKey(storageKey);
                }
                _testStorageKeys.Clear();
            }

            lock (_cacheLock)
            {
                _cache.Clear();
                _isDirty = true;
            }

            Flush();
        }

        /// <summary>
        ///     立即将所有缓存的更改持久化到磁盘，并停止所有缓冲计时器。
        /// </summary>
        public static void Save()
        {
            Flush();
        }

        private static void Flush()
        {
            _flushTimerHandle?.Remove();
            _flushTimerHandle = null;
            _fullTimerHandle?.Remove();
            _fullTimerHandle = null;

            lock (_cacheLock)
            {
                if (!_isDirty) return;
                SavePrefs();
                _isDirty = false;
            }
        }

        private static void OnFlushTimer()
        {
            try
            {
                Flush();
            }
            catch
            {
                // 只重试定时保存，显式 Save 的失败交给调用方处理。
                if (!ManagerSingletonRuntime.IsApplicationQuitting && TimerManager.TryGetInstance(out TimerManager manager))
                    _flushTimerHandle = manager.AddTimer(FULL_INTERVAL, OnFlushTimer, true);
                throw;
            }
        }

        private static string SerializeForCache<T>(T value, Type type)
        {
            if (type == typeof(int))
            {
                return ((int)(object)value).ToString();
            }

            if (type == typeof(float))
            {
                return ((float)(object)value).ToString("R");
            }

            if (type == typeof(string))
            {
                return (string)(object)value;
            }

            if (type == typeof(bool))
            {
                return ((bool)(object)value).ToString();
            }

            return JsonConvert.SerializeObject(value, Formatting.None);
        }

        private static void CommitToPlayerPrefs<T>(string key, T value, Type type, string serialized)
        {
            if (KeyPrefixForTests != null) _testStorageKeys.Add(key);
            if (type == typeof(int))
            {
                PlayerPrefs.SetInt(key, (int)(object)value);
                return;
            }

            if (type == typeof(float))
            {
                PlayerPrefs.SetFloat(key, (float)(object)value);
                return;
            }

            if (type == typeof(bool))
            {
                PlayerPrefs.SetInt(key, (bool)(object)value ? 1 : 0);
                return;
            }

            SetString(key, serialized);
        }

        private static void ValidateKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("PlayerPrefs 键为空", nameof(key));
            }
        }

        private static string GetStorageKey(string key)
        {
            return KeyPrefixForTests == null ? key : $"{KeyPrefixForTests}:{key}";
        }

        /// <summary>
        ///     供测试模拟重新加载时清除进程内缓存，不会修改 PlayerPrefs 数据。
        /// </summary>
        internal static void ResetCacheForTests()
        {
            SetString = PlayerPrefs.SetString;
            SavePrefs = PlayerPrefs.Save;
            _flushTimerHandle?.Remove();
            _flushTimerHandle = null;
            _fullTimerHandle?.Remove();
            _fullTimerHandle = null;

            lock (_cacheLock)
            {
                _cache.Clear();
                _isDirty = false;
            }
        }
    }
}
