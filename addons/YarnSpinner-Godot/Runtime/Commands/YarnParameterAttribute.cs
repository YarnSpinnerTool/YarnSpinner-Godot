#nullable disable
using System;

namespace YarnSpinnerGodot;


/// <summary>
/// abstract parent class for all attributes on yarn action parameters
/// </summary>
[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
public abstract class YarnParameterAttribute : Attribute { }