using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.UI;

namespace JxTerminal.Models;

/// <summary>
/// Base for persisted models that the UI renders reactively.
/// <para>
/// Values live in plain fields so they are immediately consistent on every thread (sessions,
/// sync and transfers update models from background threads, and serializers read them back).
/// A single <see cref="State{T}"/> version counter carries the reactivity: getters call
/// <see cref="Track"/> so an AwAUI component that reads any property rebuilds when the model
/// changes, and setters bump the counter (marshalled to the UI thread by AwAUI when needed).
/// </para>
/// </summary>
public abstract class ReactiveModel
{
    private readonly State<int> _version = new(0);

    /// <summary>Raised synchronously on the writing thread with the changed property name.</summary>
    public event Action<string>? Changed;

    /// <summary>Registers a dependency on this model for the currently building component.</summary>
    protected void Track() => _ = _version.Value;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string propertyName = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        NotifyChanged(propertyName);
        return true;
    }

    /// <summary>Signals a change that did not go through <see cref="Set{T}"/> (e.g. nested objects).</summary>
    public void NotifyChanged(string propertyName = "")
    {
        _version.Update(v => unchecked(v + 1));
        Changed?.Invoke(propertyName);
    }
}
