using System;
using System.Linq.Expressions;
using System.Reflection;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Subscribes a handler to Contracted's public static <c>ContractProgressionEvents.Published</c>
    /// event once per session. The event's delegate type is Contracted's, so a delegate of that type
    /// is compiled around <see cref="Dispatch"/> and handed to the event's public add accessor; each
    /// event reaches the handler as an <see cref="object"/>. A handler throw is caught here, so
    /// Contracted's other subscribers still run and its listener-failure Warning never names this one.
    /// </summary>
    internal sealed class ContractProgressionEventLink
    {
        private static readonly MethodInfo DispatchMethod = typeof(ContractProgressionEventLink).GetMethod(
            nameof(Dispatch),
            BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly Action<object> _handler;
        private readonly Func<string> _label;
        private readonly Action<string> _warn;
        private readonly Action<string> _debug;

        private bool _attempted;
        private bool _subscribed;
        private Delegate _listener;
        private MethodInfo _removeMethod;
        private bool _handlerFailureWarned;

        internal ContractProgressionEventLink(
            Action<object> handler,
            Func<string> label,
            Action<string> warn,
            Action<string> debug)
        {
            _handler = handler;
            _label = label;
            _warn = warn;
            _debug = debug;
        }

        /// <summary>
        /// Subscribes to the <c>Published</c> event of the type <paramref name="findEventsType"/> returns
        /// on the first call; every later call returns the first answer and adds nothing. The lookup
        /// runs only when Contracted is loaded.
        /// </summary>
        internal bool Subscribe(bool contractedLoaded, Func<Type> findEventsType)
        {
            if (_attempted)
                return _subscribed;

            _attempted = true;
            if (!contractedLoaded)
                return false;

            try
            {
                Type eventsType = findEventsType();
                EventInfo published = eventsType?.GetEvent("Published", BindingFlags.Public | BindingFlags.Static);
                MethodInfo add = published?.GetAddMethod();
                MethodInfo remove = published?.GetRemoveMethod();
                Type handlerType = published?.EventHandlerType;
                MethodInfo invoke = handlerType?.GetMethod("Invoke");
                ParameterInfo[] parameters = invoke?.GetParameters();
                if (add == null
                    || remove == null
                    || !typeof(Delegate).IsAssignableFrom(handlerType)
                    || invoke == null
                    || invoke.ReturnType != typeof(void)
                    || parameters.Length != 1
                    || !IsReferenceType(parameters[0].ParameterType))
                {
                    return Unavailable(eventsType == null
                        ? "ContractProgressionEvents not found"
                        : "no public static event Published whose handler returns void and takes one reference-type argument");
                }

                ParameterExpression progressionEvent = Expression.Parameter(parameters[0].ParameterType, "progressionEvent");
                Delegate listener = Expression.Lambda(
                    handlerType,
                    Expression.Call(
                        Expression.Constant(this),
                        DispatchMethod,
                        Expression.Convert(progressionEvent, typeof(object))),
                    progressionEvent).Compile();
                add.Invoke(null, new object[] { listener });
                _listener = listener;
                _removeMethod = remove;
                return _subscribed = true;
            }
            catch (Exception ex)
            {
                return Unavailable("subscribing threw " + ex);
            }
        }

        /// <summary>Removes the subscription, if there is one.</summary>
        internal void Unsubscribe()
        {
            Delegate listener = _listener;
            if (listener == null)
                return;

            _listener = null;
            _removeMethod.Invoke(null, new object[] { listener });
        }

        private void Dispatch(object progressionEvent)
        {
            try
            {
                _handler(progressionEvent);
            }
            catch (Exception ex)
            {
                if (_handlerFailureWarned)
                    return;

                _handlerFailureWarned = true;
                _warn($"[Progression] A contract progression event from {_label()} could not be turned into XP; "
                    + "contract XP for such events may be missing.");
                _debug("[Progression] Contract progression handler exception: " + ex);
            }
        }

        private bool Unavailable(string detail)
        {
            _warn($"[Progression] {_label()} does not offer the contract progression event Y4NGZUpgrades listens "
                + "to; contract XP from Contracted is off.");
            _debug("[Progression] Contract progression subscribe: " + detail + ".");
            return false;
        }

        private static bool IsReferenceType(Type type)
        {
            return !type.IsValueType && !type.IsByRef && !type.IsPointer;
        }
    }
}
