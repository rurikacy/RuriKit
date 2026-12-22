using System;
using System.Collections.Generic;
using UnityEngine;

namespace RuriKit
{
    /// <summary>
    ///     按事件类型注册、移除和触发全局事件监听器。
    /// </summary>
    public static class EventManager
    {
        private static readonly Dictionary<Type, (Delegate Handler, Delegate[] Snapshot)> _listeners = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            _listeners.Clear();
        }

        /// <summary>
        ///     供测试直接验证子系统注册后的监听器清理。
        /// </summary>
        internal static void ResetStaticStateForTests()
        {
            ResetStaticState();
        }

        /// <summary>
        ///     触发指定事件类型下注册的所有监听器；单个监听器抛出的异常会被记录，且不影响其他监听器。
        /// </summary>
        /// <typeparam name="T">事件类型。</typeparam>
        /// <param name="eventData">要传递给监听器的事件数据。</param>
        public static void FireEvent<T>(T eventData)
        {
            if (_listeners.TryGetValue(typeof(T), out var listeners))
            {
                // 订阅变化后首次派发才展开委托，嵌套派发不会修改外层正在遍历的数组。
                if (listeners.Snapshot == null)
                {
                    listeners.Snapshot = listeners.Handler.GetInvocationList();
                    _listeners[typeof(T)] = listeners;
                }
                foreach (Delegate listener in listeners.Snapshot)
                {
                    try
                    {
                        ((Action<T>)listener)(eventData);
                    }
                    catch (Exception exception)
                    {
                        Debug.LogException(exception);
                    }
                }
            }
        }

        /// <summary>
        ///     为指定事件类型添加一个监听器。
        /// </summary>
        /// <typeparam name="T">事件类型。</typeparam>
        /// <param name="action">事件触发时执行的回调。为 <c>null</c> 时不执行任何操作。</param>
        public static void AddListener<T>(Action<T> action)
        {
            if (action == null) return;

            Type type = typeof(T);
            _listeners.TryGetValue(type, out var existing);
            _listeners[type] = (Delegate.Combine(existing.Handler, action), null);
        }

        /// <summary>
        ///     从指定事件类型中移除一个监听器。
        /// </summary>
        /// <typeparam name="T">事件类型。</typeparam>
        /// <param name="action">要移除的回调。为 <c>null</c> 时不执行任何操作。</param>
        public static void RemoveListener<T>(Action<T> action)
        {
            if (action == null) return;

            Type type = typeof(T);
            if (!_listeners.TryGetValue(type, out var existing)) return;

            Delegate result = Delegate.Remove(existing.Handler, action);
            if (result == null)
            {
                _listeners.Remove(type);
            }
            else
            {
                _listeners[type] = (result, null);
            }
        }
    }
}
