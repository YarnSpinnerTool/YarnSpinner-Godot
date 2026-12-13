/*
Yarn Spinner is licensed to you under the terms found in the file LICENSE.md.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Godot.Collections;
using Yarn;
using ArgumentOutOfRangeException = System.ArgumentOutOfRangeException;
using Node = Godot.Node;

#nullable enable

namespace YarnSpinnerGodot;

/// <summary>
/// A Line Cancellation Token stores information about whether a dialogue
/// presenter should stop its delivery.
/// </summary>
/// <remarks>
/// <para>
/// Main use of this is for Dialogue presenters where they receive a Line Cancellation Tokens as a parameter to
/// <see cref="DialoguePresenterBase.RunLineAsync"/>.
/// Line Cancellation Tokens indicate whether the user has requested that the
/// line's delivery should be hurried up, and whether the dialogue presenter should stop showing the current line.
/// </para>
/// <para>
/// While the main use of this type is for controlling lines (which have a generally agreed upon
/// understanding or hurrying up and skipping) this type is provided as the cancellation mechanism
/// for many different events on the <see cref="DialoguePresenterBase"/>.
/// </para>
/// </remarks>
public struct LineCancellationToken
{
    /// <summary>
    /// A <see cref="CancellationToken"/> that becomes cancelled when a <see cref="DialogueRunner"/> wishes all dialogue
    /// presenters to stop running the current content. For example, on-screen UI should be dismissed,
    /// and any ongoing audio playback should be stopped.
    /// </summary>
    public CancellationToken NextContentToken;

    // this token will ALWAYS be a dependant token on the above 

    /// <summary>
    /// A <see cref="CancellationToken"/> that becomes cancelled when a <see
    /// cref="DialogueRunner"/> wishes all dialogue presenters to speed up their
    /// delivery of their line, if appropriate. For example, UI animations
    /// should be played faster or skipped.
    /// </summary>
    /// <remarks>
    /// This token is linked to <see cref="NextContentToken"/>: if the next content token is cancelled,
    /// then this token will become cancelled as well.
    /// </remarks>
    public CancellationToken HurryUpToken;
}

/// <summary>
/// Contains methods common to sources of Yarn Spinner content: lines, options, and commands.
/// </summary>
public interface IContentSource
{
    public void RequestHurryUpContent();
    public void RequestNextContent();
}

[GlobalClass]
public partial class DialogueRunner : Godot.Node, IDialogueResponder, IContentSource
{
    public enum SaliencyStrategy
    {
        RandomBestLeastRecentlyViewed,
        FirstBestLeastRecentlyViewed,
        Best,
        First,
        Custom,
    }

    [Export] public SaliencyStrategy saliencyStrategy = SaliencyStrategy.RandomBestLeastRecentlyViewed;

    static DialogueRunner()
    {
        // See comments on below method - trigger action registration from code generation. 
        YarnSpinnerGodot.Generated.ActionRegistration.Touch();
    }

    private Dialogue? dialogue;

    /// <summary>
    /// Gets the internal <see cref="Dialogue"/> object that reads and
    /// executes the Yarn script.
    /// </summary>
    public Dialogue Dialogue
    {
        get
        {
            if (dialogue == null)
            {
                dialogue = new Yarn.Dialogue(VariableStorage);

                dialogue.Responder = this;
                if (yarnProject != null)
                {
                    dialogue.Program = yarnProject.Program;
                }
            }

            return dialogue;
        }
    }

    /// <summary>
    /// The Yarn Project containing the nodes that this Dialogue Runner
    /// runs.
    /// </summary>
    [Export] internal YarnProject? yarnProject;

    /// <summary>
    /// The object that manages the Yarn variables used by this Dialogue Runner.
    /// </summary>
    [Export] private VariableStorageBehaviour? variableStorage;

    /// <summary>
    /// If true, errors will be logged at runtime if the <see cref="yarnProject"/>
    /// on this dialogue runner has compilation errors. 
    /// </summary>
    [Export] public bool PrintProjectErrors;

    [Export] public bool allowOptionFallthrough;

    /// <summary>
    /// Gets the <see cref="YarnProject"/> asset that this dialogue runner uses.
    /// </summary>
    /// <seealso cref="SetProject(YarnProject)"/>
    public YarnProject? YarnProject => yarnProject;

    /// <summary>
    /// Gets the VariableStorage that this dialogue runner uses to store and
    /// access Yarn variables.
    /// <remarks>
    /// If there is no variable storage set an <see cref="InMemoryVariableStorage"/> will be created and used instead.
    /// </remarks>
    /// </summary>
    public VariableStorageBehaviour VariableStorage
    {
        get
        {
            // If we don't  have a variable storage, create an in
            // InMemoryVariableStorage and use that.
            if (variableStorage == null)
            {
                var memoryStorage = new InMemoryVariableStorage();
                AddChild(memoryStorage);
                memoryStorage.Name = nameof(InMemoryVariableStorage);
                variableStorage = memoryStorage;
            }

            return variableStorage;
        }
        set
        {
            variableStorage = value;
            Dialogue.VariableStorage = value;
        }
    }

    [Export] internal LineProviderBehaviour? lineProvider;

    /// <summary>
    ///  Gets the <see cref="ILineProvider"/> that this dialogue runner uses
    ///  to fetch localized line content.
    /// </summary>
    public ILineProvider LineProvider
    {
        get
        {
            if (!IsInstanceValid(lineProvider))
            {
                // No line provider was created. We'll need to create one.
                var textProvider = new TextLineProvider();
                textProvider.Name = nameof(TextLineProvider);
                lineProvider = textProvider;
                // make sure to set the YarnProject before adding the provider to the scene tree 
                lineProvider.YarnProject = yarnProject;
                AddChild(textProvider);
            }

            return lineProvider;
        }
    }

    /// <summary>
    /// The list of dialogue presenters that the dialogue runner delivers content
    /// to.
    /// </summary>
    [Export] public Array<Godot.Node?>? dialoguePresenters;

    /// <summary>
    /// Gets a value that indicates if the dialogue is actively
    /// running.
    /// </summary>
    public bool IsDialogueRunning => Dialogue.IsActive;

    /// <summary>
    /// Whether the dialogue runner will immediately start running dialogue
    /// after loading.
    /// </summary>
    [Export] public bool autoStart;

    /// <summary>
    /// The name of the node that will start running immediately after
    /// loading.
    /// </summary>
    /// <remarks>This value must be the name of a node present in <see
    /// cref="YarnProject"/>.</remarks>
    /// <seealso cref="YarnProject"/>
    /// <seealso cref="StartDialogue(string)"/>
    [Export] public string? startNode;

    /// <summary>
    /// If this value is set, when an option is selected, the line contained
    /// in it (<see cref="OptionSet.Option.Line"/>) will be delivered to the
    /// dialogue runner's dialogue presenters as though it had been written as a
    /// separate line.
    /// </summary>
    /// <remarks>
    /// This allows a Yarn script to
    /// </remarks>
    [Export] public bool runSelectedOptionAsLine;


    /// <summary>
    /// A signal that is emitted when a <see
    /// cref="Command"/> is received and no command handler was able to
    /// handle it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Use this method to dispatch a command to other parts of your game.
    /// This method is only called if the <see cref="Command"/> has not been
    /// handled by a command handler that has been added to the <see
    /// cref="DialogueRunner"/>, or by a method on a <see
    /// cref="MonoBehaviour"/> in the scene with the attribute <see
    /// cref="YarnCommandAttribute"/>.
    /// </para>
    /// <para style="hint">
    /// When a command is delivered in this way, the <see
    /// cref="DialogueRunner"/> will not pause execution. If you want a
    /// command to make the DialogueRunner pause execution, see <see
    /// cref="AddCommandHandler(string, Delegate)"/>.
    /// </para>
    /// <para>
    /// This method receives the full text of the command, as it appears
    /// between the <c>&lt;&lt;</c> and <c>&gt;&gt;</c> markers.
    /// </para>
    /// </remarks>
    /// <seealso cref="AddCommandHandler(string, Delegate)"/>
    /// <seealso cref="YarnCommandAttribute"/>
    [Signal]
    public delegate void onUnhandledCommandEventHandler(string commandText);

    /// <summary>
    /// Gets a completed <see cref="YarnTask{DialogueOption}"/> that
    /// contains a <see langword="null"/> value.
    /// </summary>
    /// <remarks>dialogue presenters can return this value from their <see
    /// cref="DialoguePresenterBase.RunOptionsAsync(DialogueOption[],
    /// CancellationToken)" method to indicate that no option was selected.
    /// />
    public static YarnTask<DialogueOption?> NoOptionSelected
    {
        get { return YarnTask.FromResult<DialogueOption?>(null); }
    }


    /// <summary>
    /// source for controlling if the current dialogue should be cancelled
    /// </summary>
    private CancellationTokenSource? dialogueCancellationSource;

    /// <summary>
    /// source for controlling if the current content (so a line, command, etc) should be cancelled
    /// </summary>
    private CancellationTokenSource? currentContentCancellationSource;

    /// <summary>
    /// source for controlling if the current content (so a line, command, etc) should be hurried up
    /// </summary>
    private CancellationTokenSource? currentContentHurryUpSource;

    private CancellationTokenSource? destroyCancellationToken;

    /// <summary>
    /// Used to control the completion event of stopping dialogue.
    /// </summary>
    /// <remarks>
    /// Because the completion of stopping dialogue is calling <see cref="IDialogueResponder.HandleDialogueComplete"/> and we want this method to wait until then we use this to cause that behaviour.
    /// </remarks>
    private YarnTaskCompletionSource? dialogueCancellationCompletion;


    public override void _EnterTree()
    {
        base._EnterTree();
        dialogueCancellationCompletion = new();
        destroyCancellationToken = new();
    }

    /// <summary>
    /// Called by Godot to start running dialogue if <see cref="autoStart"/>
    /// is enabled.
    /// </summary>
    public override void _Ready()
    {
        if (IsInstanceValid(VariableStorage) && IsInstanceValid(yarnProject))
        {
            this.VariableStorage.Program = this.YarnProject!.Program;
        }

        if (IsInstanceValid(yarnProject))
        {
            this.LineProvider.YarnProject = this.YarnProject;
            CheckCompilationErrors();
        }

        dialoguePresenters ??= [];
        foreach (var presenter in dialoguePresenters)
        {
            if (presenter == null ||
                presenter is not DialoguePresenterBase && presenter.GetScript().Obj is not GDScript)
            {
                GD.PushError(
                    $"Node {presenter?.Name} ({presenter?.GetType()}) added to {nameof(dialoguePresenters)} does not appear to be a dialogue presenter. " +
                    $"Ensure only dialogue presenters are added to {nameof(dialoguePresenters)}.");
            }
        }

        if (autoStart)
        {
            AutoStart().Forget();
        }
    }

    private async YarnTask AutoStart()
    {
        if (string.IsNullOrWhiteSpace(startNode))
        {
            GD.PushError(
                $"Auto Start was enabled on this {nameof(DialogueRunner)}, but no {nameof(startNode)} was provided");
            return;
        }

        await YarnTask.NextFrame();
        if (!IsInstanceValid(this))
        {
            return;
        }

        await RunDialogue(startNode);
    }

    /// <summary>
    /// Stops the dialogue immediately, and cancels any currently running
    /// dialogue presenters.
    /// </summary>
    public async YarnTask Stop()
    {
        // if dialogue isn't running we can't stop it
        if (dialogueCancellationSource == null)
        {
            return;
        }

        // if we are in the process of cancelling we also can't stop the content
        if (dialogueCancellationCompletion != null)
        {
            return;
        }

        dialogueCancellationCompletion = new YarnTaskCompletionSource();

        // this calls handle completion callbacks which does the other clean up
        await Dialogue.Stop();

        await dialogueCancellationCompletion.Task;
        dialogueCancellationCompletion = null;
        dialogueCancellationSource = null;
    }

    /// <summary>
    /// Similar to <see cref="StartDialogueForget"/>. Exposes the async Stop() to GDScript.
    /// </summary>
    public void StopForget()
    {
        Stop().Forget();
    }

    /// <summary>
    /// Stop the dialogue, wait for it to clean up, and then await starting the new dialogue
    /// contained in nodeName.
    /// </summary> 
    public async YarnTask ChangeDialogue(string nodeName)
    {
        if (IsDialogueRunning)
        {
            await Stop();
        }

        StartDialogue(nodeName);
    }


    /// <summary>
    /// Similar to <see cref="StartDialogueForget"/>. Exposes ChangeDialogue(nodeName) to GDScript.
    /// </summary>
    /// <param name="nodeName"></param>
    public void ChangeDialogueForget(string nodeName)
    {
        ChangeDialogue(nodeName).Forget();
    }

    /// <summary>
    /// Called by Godot to cancel the current dialogue when the Dialogue
    /// Runner is destroyed.
    /// </summary>
    public override void _ExitTree()
    {
        dialogueCancellationSource?.Dispose();
        dialogueCancellationSource = null;
        destroyCancellationToken?.Dispose();
        destroyCancellationToken = null;
    }

    /// <summary>
    /// Gets a <see cref="YarnTask"/> that completes when the dialogue
    /// runner finishes its dialogue.
    /// </summary>
    /// <remarks>
    /// If the dialogue is not currently running when this property is
    /// accessed, the property returns a task that is already complete.
    /// </remarks>
    public YarnTask DialogueTask
    {
        get
        {
            async YarnTask WaitUntilComplete()
            {
                while (IsDialogueRunning)
                {
                    await YarnTask.NextFrame();
                    if (!IsInstanceValid(this))
                    {
                        return;
                    }
                }
            }

            if (IsDialogueRunning)
            {
                return WaitUntilComplete();
            }
            else
            {
                return YarnTask.CompletedTask;
            }
        }
    }


    /// <summary>
    /// Adds the new presenter into the collection of dialogue presenters the runner will inform of important dialogue events.
    /// </summary>
    /// <param name="presenter">the new presenter to add</param>
    public void AddPresenter(Node presenter)
    {
        dialoguePresenters ??= [];
        dialoguePresenters.Add(presenter);
    }

    /// <summary>
    /// Removes the requested parameter from the collection of presenters
    /// </summary>
    /// <param name="presenter">the presenter to remove</param>
    /// <returns>true if the presenter was in the collection, false otherwise</returns>
    public bool RemovePresenter(Node presenter)
    {
        dialoguePresenters ??= [];
        return dialoguePresenters.Remove(presenter);
    }

    /// <inheritdoc />
    public async ValueTask PrepareForLines(List<string> lineIDs, CancellationToken token)
    {
        await this.LineProvider.PrepareForLinesAsync(lineIDs, token);
    }

    /// <inheritdoc />
    public async ValueTask HandleDialogueComplete()
    {
        // cleaning up the old cancellation token
        currentContentCancellationSource?.Dispose();
        currentContentCancellationSource = null;
        currentContentHurryUpSource?.Dispose();
        currentContentHurryUpSource = null;
        dialogueCancellationSource?.Dispose();

        var pendingTasks = new HashSet<YarnTask>();
        foreach (var view in this.dialoguePresenters!)
        {
            if (!IsInstanceValid(view))
            {
                // The view doesn't exist. Skip it.
                continue;
            }

            // Tell all of our views that the dialogue has finished
            async YarnTask RunCompletion()
            {
                try
                {
                    if (view is DialoguePresenterBase dpb)
                    {
                        await dpb.OnDialogueCompleteAsync(this.destroyCancellationToken!.Token);
                    }
                }
                catch (System.Exception e)
                {
                    GD.PushError(e, view);
                }
            }

            YarnTask task = RunCompletion();

            pendingTasks.Add(task);
        }

        // Wait for all views to finish doing their clean up
        await YarnTask.WhenAll(pendingTasks);

        // finally we flag the cancellation as done
        // this lets stop know that all views have been informed as to the cancellation
        dialogueCancellationCompletion?.TrySetResult();
    }

    /// <inheritdoc />
    public async ValueTask HandleNodeComplete(string node, CancellationToken token)
    {
        foreach (var presenter in dialoguePresenters!)
        {
            if (presenter == null)
            {
                continue;
            }

            if (!presenter.IsInsideTree())
            {
                continue;
            }

            if (presenter is DialoguePresenterBase dpb)
            {
                await dpb.OnNodeExit(node, token);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask HandleNodeStart(string node, CancellationToken token)
    {
        foreach (var presenter in dialoguePresenters!)
        {
            if (presenter == null)
            {
                continue;
            }

            if (!presenter.IsInsideTree())
            {
                continue;
            }

            if (presenter is DialoguePresenterBase dpb)
            {
                await dpb.OnNodeEnter(node, token);
            }
        }
    }

    /// <inheritdoc />
    public bool CanCallFunction(string functionName)
    {
        return functionName switch
        {
            // If this is an engine-provided function, we'll handle it
            StandardLibrary.EngineProvidedFunctionNames.Visited => true,
            StandardLibrary.EngineProvidedFunctionNames.VisitedCount => true,

            // Otherwise, forward it to the action invoker to find out if they can handle it
            _ => ActionInvoker.CanInvoke(functionName),
        };
    }

    /// <inheritdoc />
    public async ValueTask<IConvertible> InvokeFunction(string functionName, IConvertible[] parameters,
        CancellationToken token)
    {
        return functionName switch
        {
            // If this is an engine-provided function, it's on us to handle
            StandardLibrary.EngineProvidedFunctionNames.Visited => GetNodeVisitCount(this, parameters) > 0,
            StandardLibrary.EngineProvidedFunctionNames.VisitedCount => GetNodeVisitCount(this, parameters),

            // Otherwise, forward it to the action invoker who can (hopefully) handle it
            _ => await ActionInvoker.Invoke(functionName, parameters, token),
        };

        static int GetNodeVisitCount(DialogueRunner runner, IConvertible[] parameters)
        {
            // Check our parameter count and extract the first parameter from it, and use that to ask the Dialogue for the visit count
            if (parameters.Length == 0)
            {
                throw new InvalidOperationException(
                    "Internal error: visit-count-tracking function called with not enough parameters");
            }

            var nodeName = parameters[0].ToString();
            return (int)runner.Dialogue.GetNodeVisitCount(nodeName!);
        }
    }

    /// <inheritdoc />
    public async ValueTask HandleCommand(Command command, CancellationToken token)
    {
        // if we have an existing cancellation source we will still dispose of it before creating a new one linked to the dialogue token
        // but this is HIGHLY likely indicative of an issue inside the dialogue runner
        if (currentContentCancellationSource != null)
        {
            GD.PrintErr(
                "Encountered a non-null current content cancellation token during Handle Command, this is likely a bug.");
        }

        currentContentCancellationSource?.Dispose();
        currentContentHurryUpSource?.Dispose();

        var mainToken = dialogueCancellationSource?.Token ?? CancellationToken.None;
        currentContentCancellationSource = CancellationTokenSource.CreateLinkedTokenSource(mainToken, token);

        // now we make a new dependant hurry up cancellation token
        currentContentHurryUpSource =
            CancellationTokenSource.CreateLinkedTokenSource(currentContentCancellationSource.Token);
        var metaToken = new LineCancellationToken
        {
            NextContentToken = currentContentCancellationSource.Token,
            HurryUpToken = currentContentHurryUpSource.Token,
        };

        List<YarnTask> commandNotification = new List<YarnTask>();
        dialoguePresenters ??= [];
        foreach (var presenter in dialoguePresenters)
        {
            if (!IsInstanceValid(presenter))
            {
                continue;
            }

            if (presenter is DialoguePresenterBase dpb)
            {
                commandNotification.Add(dpb.RunCommand(command, metaToken));
            }
        }

        await YarnTask.WhenAll(commandNotification);

        await ActionInvoker.Invoke(command, this, metaToken);

        // finally we need to clean up our tokens for the next piece of content
        currentContentCancellationSource?.Dispose();
        currentContentHurryUpSource?.Dispose();
        currentContentCancellationSource = null;
        currentContentHurryUpSource = null;
    }

    private async YarnTask PresentLine(LocalizedLine line, CancellationToken token)
    {
        // if we have an existing cancellation source for this line we will still dispose of it before creating a new one linked to the dialogue token
        // but this is HIGHLY likely indicative of an issue inside the dialogue runner
        if (currentContentCancellationSource != null)
        {
            GD.PrintErr(
                "Encountered a non-null current content cancellation token during Present Line, this is likely a bug.");
        }

        currentContentCancellationSource?.Dispose();
        currentContentHurryUpSource?.Dispose();

        currentContentCancellationSource = CancellationTokenSource.CreateLinkedTokenSource(token);

        // now we make a new dependant hurry up cancellation token
        currentContentHurryUpSource =
            CancellationTokenSource.CreateLinkedTokenSource(currentContentCancellationSource.Token);
        var metaToken = new LineCancellationToken
        {
            NextContentToken = currentContentCancellationSource.Token,
            HurryUpToken = currentContentHurryUpSource.Token,
        };

        var pendingTasks = new HashSet<YarnTask>();
        this.dialoguePresenters ??= [];
        foreach (var view in this.dialoguePresenters)
        {
            if (!IsInstanceValid(view))
            {
                // The view doesn't exist. Skip it.
                continue;
            }

            if (!view.IsInsideTree())
            {
                // The view is not enabled. Skip it.
                continue;
            }

            // Tell all of our views to run this line, and give them a
            // cancellation token they can use to interrupt the line if needed.
            async YarnTask RunLineAndInvokeCompletion(DialoguePresenterBase view, LocalizedLine line,
                LineCancellationToken token)
            {
                try
                {
                    // Run the line and wait for it to finish
                    await view.RunLineAsync(line, token);
                }
                catch (System.OperationCanceledException)
                {
                    // The line presenter cancelled (rather than returning.)
                    // This probably wasn't intended - they should clean up
                    // and return null.
                    GD.PrintErr(
                        $"Dialogue presenter {((Node)view).Name} threw an {nameof(System.OperationCanceledException)} when running its {nameof(DialoguePresenterBase.RunLineAsync)} method. Dialogue presenters should not throw this exception; instead, clean up any needed user-facing content, and return.",
                        view);
                }
                catch (System.Exception e)
                {
                    // If a dialogue presenter throws an exception, we need
                    // to return, because the dialogue runner is waiting for
                    // our task to complete. We'll log the exception so that
                    // it's not lost, and exit here.
                    GD.PrintErr(e, view);
                }
            }

            if (view is DialoguePresenterBase dpb)
            {
                YarnTask task = RunLineAndInvokeCompletion(dpb, line, metaToken);
                pendingTasks.Add(task);
            }
        }

        // Wait for all line view tasks to finish delivering the line.
        await YarnTask.WhenAll(pendingTasks);

        // We're done; dispose of the cancellation sources. (Null-check them because if we're leaving play mode, then these references may no longer be valid.)
        currentContentCancellationSource?.Dispose();
        currentContentHurryUpSource?.Dispose();
        currentContentCancellationSource = null;
        currentContentHurryUpSource = null;
    }

    // todo port GDScript presenter logic
    /// <summary>
    /// Runs a localised line on all dialogue presenters.
    /// </summary>
    /// <remarks>
    /// This method can be called from two places: 1. when a line is being run,
    /// and 2. when an option has been selected and <see
    /// cref="runSelectedOptionAsLine"/> is <see langword="true"/>.
    /// </remarks>
    /// <param name="localisedLine"></param>
    /// <returns></returns>
    // private async YarnTask RunLocalisedLine(LocalizedLine localisedLine)
    // {
    //     // Create a new cancellation source for this line, linked to the
    //     // dialogue cancellation (if we have one). Dispose of the previous one,
    //     // if we have it.
    //     currentLineCancellationSource?.Dispose();
    //     currentLineHurryUpSource?.Dispose();
    //
    //     if (dialogueCancellationSource != null)
    //     {
    //         currentLineCancellationSource =
    //             CancellationTokenSource.CreateLinkedTokenSource(dialogueCancellationSource.Token);
    //     }
    //     else
    //     {
    //         currentLineCancellationSource = new CancellationTokenSource();
    //     }
    //
    //     // now we make a new dependant hurry up cancellation token
    //     currentLineHurryUpSource =
    //         CancellationTokenSource.CreateLinkedTokenSource(currentLineCancellationSource.Token);
    //     var metaToken = new LineCancellationToken
    //     {
    //         NextLineToken = currentLineCancellationSource.Token,
    //         HurryUpToken = currentLineHurryUpSource.Token,
    //     };
    //
    //     var pendingTasks = new HashSet<YarnTask>();
    //     dialoguePresenters ??= [];
    //     foreach (var presenter in this.dialoguePresenters)
    //     {
    //         if (!IsInstanceValid(presenter))
    //         {
    //             // The presenter doesn't exist. Skip it.
    //             continue;
    //         }
    //
    //         if (presenter is DialoguePresenterBase asyncPresenter)
    //         {
    //             // Tell all of our presenters to run this line, and give them a
    //             // cancellation token they can use to interrupt the line if needed.
    //
    //             async YarnTask RunLineAndInvokeCompletion(LineCancellationToken token)
    //             {
    //                 try
    //                 {
    //                     // Run the line and wait for it to finish
    //                     await asyncPresenter.RunLineAsync(localisedLine, token);
    //                 }
    //                 catch (Exception e)
    //                 {
    //                     GD.PushError(e, presenter);
    //                 }
    //             }
    //
    //             YarnTask task = RunLineAndInvokeCompletion(metaToken);
    //
    //             pendingTasks.Add(task);
    //         }
    //         else if (presenter.GetScript().Obj != null && presenter.GetScript().As<Resource>() is GDScript)
    //         {
    //             async YarnTask WaitForGDScriptPresenter(Godot.Node gdscriptPresenter)
    //             {
    //                 const string gdscriptMethodName = "run_line_async";
    //                 if (!gdscriptPresenter.HasMethod(gdscriptMethodName))
    //                 {
    //                     return;
    //                 }
    //
    //                 var methodReturn = gdscriptPresenter.Call(gdscriptMethodName,
    //                     LocalizedLineToDict(localisedLine));
    //                 if (methodReturn.Obj != null &&
    //                     methodReturn.As<GodotObject>().GetClass() == "GDScriptFunctionState")
    //                 {
    //                     //  GDScript method with await statements - wait for them to finish.
    //                     await ((SceneTree)Engine.GetMainLoop()).ToSignal(methodReturn.AsGodotObject(), "completed");
    //                 }
    //             }
    //
    //             pendingTasks.Add(WaitForGDScriptPresenter(presenter));
    //         }
    //     }
    //
    //     // Wait for all line presenter tasks to finish delivering the line.
    //     await YarnTask.WhenAll(pendingTasks);
    //     if (!IsInstanceValid(this))
    //     {
    //         // dialogue runner may have been deleted while awaiting.
    //         return;
    //     }
    //     // We're done; dispose of the cancellation sources. (Null-check them because if we're leaving play mode, then these references may no longer be valid.)
    //
    //     currentLineCancellationSource?.Dispose();
    //     currentLineCancellationSource = null;
    //
    //     currentLineHurryUpSource?.Dispose();
    //     currentLineHurryUpSource = null;
    // }


    // private async YarnTask OnOptionsReceivedAsync(OptionSet options)
    // {
    //     // Create a cancellation source that represents 'we don't need you to
    //     // select an option anymore'. Link it to the dialogue cancellation
    //     // source, so that if dialogue gets cancelled, all options get
    //     // cancelled.
    //     CancellationTokenSource optionCancellationSource;
    //     if (dialogueCancellationSource != null)
    //     {
    //         optionCancellationSource =
    //             CancellationTokenSource.CreateLinkedTokenSource(dialogueCancellationSource.Token);
    //     }
    //     else
    //     {
    //         optionCancellationSource = new CancellationTokenSource();
    //     }
    //
    //     DialogueOption[] localisedOptions = new DialogueOption[options.Options.Length];
    //     for (int i = 0; i < options.Options.Length; i++)
    //     {
    //         var opt = options.Options[i];
    //         LocalizedLine localizedLine =
    //             await LineProvider.GetLocalizedLineAsync(opt.Line, optionCancellationSource.Token);
    //         localizedLine.Source = this;
    //         if (!IsInstanceValid(this))
    //         {
    //             return;
    //         }
    //
    //         if (localizedLine == LocalizedLine.InvalidLine)
    //         {
    //             GD.PushError($"Failed to get a localised line for line {opt.Line.ID} (option {i + 1})!");
    //         }
    //
    //         localisedOptions[i] = new DialogueOption
    //         {
    //             DialogueOptionID = opt.ID,
    //             IsAvailable = opt.IsAvailable,
    //             Line = localizedLine,
    //             TextID = opt.Line.ID,
    //         };
    //     }
    //
    //     var dialogueSelectionTCS = new YarnTaskCompletionSource<DialogueOption?>();
    //
    //     async YarnTask WaitForOptionsPresenter(DialoguePresenterBase? presenter)
    //     {
    //         if (presenter == null)
    //         {
    //             return;
    //         }
    //
    //         var result = await presenter.RunOptionsAsync(localisedOptions, optionCancellationSource.Token);
    //         if (!IsInstanceValid(this))
    //         {
    //             return;
    //         }
    //
    //         if (result != null)
    //         {
    //             // We no longer need the other presenters, so tell them to stop
    //             // by cancelling the option selection.
    //             optionCancellationSource.Cancel();
    //             dialogueSelectionTCS.TrySetResult(result);
    //         }
    //     }
    //
    //     async YarnTask WaitForGDScriptPresenter(Godot.Node gdScriptPresenter)
    //     {
    //         const string gdscriptMethodName = "run_options_async";
    //         if (!gdScriptPresenter.HasMethod(gdscriptMethodName))
    //         {
    //             return;
    //         }
    //
    //         const int noOptionSelected = -99;
    //         int selectedOption = noOptionSelected;
    //         var methodReturn = gdScriptPresenter.Call(gdscriptMethodName,
    //             DialogueOptionsToDictArray(localisedOptions),
    //             Callable.From((int gdScriptSetOption) => selectedOption = gdScriptSetOption));
    //
    //
    //         if (methodReturn.Obj != null && methodReturn.As<GodotObject>().GetClass() == "GDScriptFunctionState")
    //         {
    //             // callable is from GDScript with await statements
    //             await ((SceneTree)Engine.GetMainLoop()).ToSignal(methodReturn.AsGodotObject(), "completed");
    //         }
    //
    //         if (!IsInstanceValid(this))
    //         {
    //             return;
    //         }
    //
    //         // selectedOption will be set by the Callable sent to the GDScript presenter.
    //
    //         await YarnTask.NextFrame();
    //         if (!IsInstanceValid(this))
    //         {
    //             // dialogue runner may have been deleted while awaiting.
    //             return;
    //         }
    //
    //
    //         // if we got this far, selectedOption is not null anymore
    //         DialogueOption? result =
    //             localisedOptions.FirstOrDefault(option => option.DialogueOptionID == selectedOption);
    //
    //         dialogueSelectionTCS.TrySetResult(result);
    //     }
    //
    //     var pendingTasks = new List<YarnTask>();
    //     dialoguePresenters ??= [];
    //     foreach (var presenter in this.dialoguePresenters)
    //     {
    //         if (!IsInstanceValid(presenter))
    //         {
    //             continue;
    //         }
    //
    //         if (presenter is DialoguePresenterBase asyncPresenter)
    //         {
    //             pendingTasks.Add(WaitForOptionsPresenter(asyncPresenter));
    //         }
    //         else if (presenter.GetScript().Obj is GDScript)
    //         {
    //             pendingTasks.Add(WaitForGDScriptPresenter(presenter));
    //         }
    //     }
    //
    //     await YarnTask.WhenAll(pendingTasks);
    //     if (!IsInstanceValid(this))
    //     {
    //         // dialogue runner may have been deleted while awaiting.
    //         return;
    //     }
    //
    //     // at this point now every presenter has finished their handling of the options
    //     // the first one to return a non-null value will be the one that is chosen option
    //     // or if everyone returned null that's an error
    //     DialogueOption? selectedOption;
    //
    //     try
    //     {
    //         selectedOption = await dialogueSelectionTCS.Task;
    //     }
    //     catch (Exception e)
    //     {
    //         // If a presenter threw an exception while getting the option,
    //         // propagate it
    //         GD.PushError(e);
    //         return;
    //         // throw;
    //     }
    //
    //     if (!IsInstanceValid(this))
    //     {
    //         return;
    //     }
    //
    //     optionCancellationSource.Dispose();
    //
    //     if (dialogueCancellationSource?.IsCancellationRequested ?? false)
    //     {
    //         // We received a request to cancel dialogue while waiting for a
    //         // choice. Stop here, and do not provide it to the Dialogue.
    //         return;
    //     }
    //
    //     if (selectedOption == null)
    //     {
    //         if (allowOptionFallthrough)
    //         {
    //             Dialogue.SetSelectedOption(Dialogue.NoOptionSelected);
    //         }
    //         else
    //         {
    //             // None of our option views returned an option, and our dialogue wasn't cancelled, and we've said we don't want to do fallthrough.
    //             // That's not allowed, because we don't know what to do next!
    //             GD.PushError(
    //                 $"All presenters have returned from {nameof(DialoguePresenterBase.RunOptionsAsync)} but none returned an option, and fallthrough is disabled. This is not allowed.");
    //             return;
    //         }
    //     }
    //     else
    //     {
    //         Dialogue.SetSelectedOption(selectedOption.DialogueOptionID);
    //
    //
    //         if (runSelectedOptionAsLine)
    //         {
    //             // Run the selected option's line content as though we had received
    //             // it as a line.
    //             await RunLocalisedLine(selectedOption.Line);
    //         }
    //     }
    //
    //     if (dialogueCancellationSource?.IsCancellationRequested ?? false)
    //     {
    //         // Our dialogue has been cancelled. Don't continue the dialogue.
    //         return;
    //     }
    //     else
    //     {
    //         // Proceed to the next piece of dialogue content.
    //         Dialogue.Continue();
    //     }
    // }
    //

    /// <inheritdoc />
    public async ValueTask HandleLine(Line line, CancellationToken token)
    {
        var metaTokenSource =
            CancellationTokenSource.CreateLinkedTokenSource(dialogueCancellationSource?.Token ?? CancellationToken.None,
                token);

        if (this == null || metaTokenSource.IsCancellationRequested)
        {
            return;
        }

        var localisedLine = await LineProvider.GetLocalizedLineAsync(line, metaTokenSource.Token);
        localisedLine.Source = this;

        if (localisedLine == LocalizedLine.InvalidLine)
        {
            GD.PrintErr($"Failed to get a localised line for {line.ID}!");
        }

        await PresentLine(localisedLine, metaTokenSource.Token);
    }

    /// <inheritdoc />
    public async ValueTask<int> HandleOptions(OptionSet options, CancellationToken token)
    {
        // if we have an existing cancellation source for this option group we will still dispose of it before creating a new one linked to the dialogue token
        // but this is HIGHLY likely indicative of an issue inside the dialogue runner
        if (currentContentCancellationSource != null)
        {
            GD.PrintErr(
                "Encountered a non-null current content cancellation token during Handle Options, this is likely a bug.");
        }

        currentContentCancellationSource?.Dispose();
        currentContentHurryUpSource?.Dispose();

        var metaTokenSource =
            CancellationTokenSource.CreateLinkedTokenSource(dialogueCancellationSource?.Token ?? CancellationToken.None,
                token);
        currentContentCancellationSource = CancellationTokenSource.CreateLinkedTokenSource(metaTokenSource.Token);

        // now we make a new dependant hurry up cancellation token
        currentContentHurryUpSource =
            CancellationTokenSource.CreateLinkedTokenSource(currentContentCancellationSource.Token);
        var metaToken = new LineCancellationToken
        {
            NextContentToken = currentContentCancellationSource.Token,
            HurryUpToken = currentContentHurryUpSource.Token,
        };

        DialogueOption[] localisedOptions = new DialogueOption[options.Options.Length];
        for (int i = 0; i < options.Options.Length; i++)
        {
            if (currentContentCancellationSource.Token.IsCancellationRequested)
            {
                throw new OperationCanceledException();
            }

            var opt = options.Options[i];
            LocalizedLine localizedLine =
                await LineProvider.GetLocalizedLineAsync(opt.Line, currentContentCancellationSource.Token);
            localizedLine.Source = this;

            if (localizedLine == LocalizedLine.InvalidLine)
            {
                GD.PrintErr($"Failed to get a localised line for line {opt.Line.ID} (option {i + 1})!");
            }

            localisedOptions[i] = new DialogueOption
            {
                DialogueOptionID = opt.ID,
                IsAvailable = opt.IsAvailable,
                Line = localizedLine,
                TextID = opt.Line.ID,
            };
        }

        DialogueOption? selectedOption = null;

        async YarnTask WaitForOptionsView(DialoguePresenterBase view)
        {
            try
            {
                var result = await view.RunOptionsAsync(localisedOptions, metaToken);
                if (result != null)
                {
                    // We no longer need the other views, so tell them to stop
                    // by cancelling the option selection.
                    currentContentCancellationSource?.Cancel();
                    selectedOption = result;
                }
            }
            catch (System.OperationCanceledException)
            {
                // The options presenter cancelled (rather than returning
                // null.) This probably wasn't intended - they should clean
                // up and return null.
                GD.PrintErr(
                    $"Dialogue presenter {((Node)view).Name} threw an {nameof(System.OperationCanceledException)} when running its {nameof(DialoguePresenterBase.RunOptionsAsync)} method. Dialogue presenters should not throw this exception; instead, clean up any needed user-facing content, and return null.",
                    view);
            }
            catch (System.Exception ex)
            {
                // If a dialogue presenter throws an exception, we still
                // need to return a value, because the dialogue runner is
                // waiting for our task to complete. We'll log the exception
                // so that it's not lost, and exit here.
                GD.PrintErr(ex, view);
                return;
            }
        }

        var pendingTasks = new List<YarnTask>();
        dialoguePresenters ??= [];
        foreach (var view in dialoguePresenters)
        {
            if (!IsInstanceValid(view))
            {
                continue;
            }

            if (!view.IsInsideTree())
            {
                continue;
            }

            if (view is DialoguePresenterBase dpb)
            {
                pendingTasks.Add(WaitForOptionsView(dpb));
            }
        }

        await YarnTask.WhenAll(pendingTasks);

        // at this point now every view has finished their handling of the options
        // the first one to return a non-null value will be the one that is chosen option
        // or if everyone returned null that's an error/it is to be skipped

        // at this point the option is "finished" contentwise and selection needs to happen back on the VM side
        // so we can clear up our cancellation tokens
        currentContentCancellationSource?.Dispose();
        currentContentHurryUpSource?.Dispose();
        currentContentCancellationSource = null;
        currentContentHurryUpSource = null;

        if (selectedOption == null)
        {
            if (allowOptionFallthrough)
            {
                return Yarn.Dialogue.NoOptionSelected;
            }
            else
            {
                // there are two situations now because it is possible we were cancelled during this moment
                // in that case we throw the operation cancelled exception knowing that the VM will know how to handle it
                if (dialogueCancellationSource != null && dialogueCancellationSource.IsCancellationRequested)
                {
                    throw new OperationCanceledException();
                }
                else
                {
                    // None of our option views returned an option, and our dialogue wasn't cancelled, and we've said we don't want to do fallthrough.
                    // That's not allowed, because we don't know what to do next!
                    GD.PrintErr(
                        $"All presenters have returned from {nameof(DialoguePresenterBase.RunOptionsAsync)} but none returned an option, and fallthrough is disabled. This is not allowed.");
                    throw new InvalidOperationException(
                        $"All presenters have returned from {nameof(DialoguePresenterBase.RunOptionsAsync)} but none returned an option, and fallthrough is disabled. This is not allowed.");
                }
            }
        }
        else
        {
            if (runSelectedOptionAsLine)
            {
                await PresentLine(selectedOption.Line, metaTokenSource.Token);
            }

            return selectedOption.DialogueOptionID;
        }
    }


    /// <summary>
    /// Sets the dialogue runner's Yarn Project.
    /// </summary>
    /// <remarks>
    /// If the dialogue runner is currently running (that is, <see
    /// cref="IsDialogueRunning"/> is <see langword="true"/>), an <see
    /// cref="InvalidOperationException"/> is thrown.
    /// </remarks>
    /// <param name="project">The new <see cref="YarnProject"/> to be
    /// used.</param>
    /// <exception cref="InvalidOperationException">Thrown when attempting
    /// to set a new project while a dialogue is currently
    /// running.</exception>
    public void SetProject(YarnProject project)
    {
        if (this.IsDialogueRunning)
        {
            // Can't change project if we're already running.
            throw new InvalidOperationException("Can't set project, because dialogue is currently running.");
        }

        this.yarnProject = project;

        Dialogue.Program = project.Program;
    }

    private void CheckCompilationErrors()
    {
        if (!PrintProjectErrors)
        {
            return;
        }

        if (IsInstanceValid(yarnProject) && yarnProject.ProjectErrors?.Length > 0)
        {
            GD.PushError(
                $"The yarn project at '{yarnProject.ResourcePath}' has compilation errors. " +
                "Correct the syntax in your yarn scripts to update your dialogue.");
        }
    }

    /// <summary>
    /// Starts running a node of dialogue.
    /// </summary>
    /// <remarks><paramref name="nodeName"/> must be the name of a node in
    /// <see cref="YarnProject"/>.</remarks>
    /// <param name="nodeName">The name of the node to run.</param>
    public void StartDialogue(string nodeName)
    {
        RunDialogue(nodeName).Forget();
    }


    /// <summary>
    /// Starts running a node of dialogue.
    /// </summary>
    /// <remarks>
    /// <paramref name="nodeName"/> must be the name of a node in <see cref="YarnProject"/>.
    /// <para>
    /// This task that starts will run the entire duration of the dialogue.
    /// Essentially this task will only complete once the dialogue ends or <see cref="Stop()"/> is called.
    /// </para>
    /// </remarks>
    /// <param name="nodeName">The name of the node to run.</param>
    public async YarnTask RunDialogue(string nodeName, CancellationToken cancellationToken = default)
    {
        if (!IsInstanceValid(yarnProject ))
        {
            GD.PrintErr("Can't start dialogue: no Yarn Project has been configured.", this);
            return;
            // the text is jiggly and I don't know why ?? 
            // hello world here is my jiggly text
        }

        if (yarnProject.Program == null)
        {
            // The Yarn Project asset reference is valid, but it doesn't
            // have a program, likely due to a compiler error.
            GD.PrintErr(
                $"Can't start dialogue: Yarn Project doesn't contain a valid program (possibly due to errors in the Yarn scripts?)",
                this);
            return;
        }

        // need to check here also, this should be null
        if (dialogueCancellationSource != null)
        {
            GD.PrintErr($"Can't start dialogue: there is dialogue already being run on this dialogue runner", this);
            return;
        }

        dialogueCancellationSource =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, destroyCancellationToken!.Token);
        LineProvider.YarnProject = yarnProject;

        Dialogue.Program = yarnProject.Program;
        await Dialogue.SetNode(nodeName, dialogueCancellationSource.Token);

        ApplySaliencyStrategy();

        var tasks = new List<YarnTask>();
        dialoguePresenters ??= [];
        foreach (var view in dialoguePresenters)
        {
            if (!IsInstanceValid(view))
            {
                continue;
            }

            if (!view.IsInsideTree())
            {
                continue;
            }

            if (view is DialoguePresenterBase dpb)
            {
                tasks.Add(dpb.OnDialogueStartedAsync(dialogueCancellationSource.Token));
            }
        }

        await YarnTask.WhenAll(tasks);

        // Run dialogue and wait for it to finish!
        await Dialogue.Start(dialogueCancellationSource.Token);

        // cleaning up the main token
        // we need this nulled out for the purposes of external entities asking if dialogue is running
        // and for our own early outing to avoid double starting dialogue
        dialogueCancellationSource?.Dispose();
        dialogueCancellationSource = null;
    }

    /// <summary>
    /// Sets the saliency strategy based on the value set inside of the Inspector.
    /// This is called when StartDialogue is run.
    /// This does no checking and will obliterate any custom strategies if one has been set and you change the value.
    /// </summary>
    private void ApplySaliencyStrategy()
    {
        // if we don't have any dialogue then we can't apply a saliency strategy
        if (this.dialogue == null)
        {
            return;
        }

        // likewise for variable storage
        if (this.VariableStorage == null)
        {
            return;
        }

        switch (this.saliencyStrategy)
        {
            case SaliencyStrategy.RandomBestLeastRecentlyViewed:
                this.dialogue.ContentSaliencyStrategy =
                    new Yarn.Saliency.RandomBestLeastRecentlyViewedSaliencyStrategy(this.VariableStorage);
                return;
            case SaliencyStrategy.FirstBestLeastRecentlyViewed:
                this.dialogue.ContentSaliencyStrategy =
                    new Yarn.Saliency.BestLeastRecentlyViewedSaliencyStrategy(this.VariableStorage);
                return;
            case SaliencyStrategy.Best:
                this.dialogue.ContentSaliencyStrategy = new Yarn.Saliency.BestSaliencyStrategy();
                return;
            case SaliencyStrategy.First:
                this.dialogue.ContentSaliencyStrategy = new Yarn.Saliency.FirstSaliencyStrategy();
                return;
        }
    }

    /// <summary>
    /// Requests that presenters stop showing the current content (be that line, command, or option), and prepare to show the next piece of content.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The specific behaviour of what happens when this method is called depends on the implementation of the Dialogue Runner's current dialogue presenters.
    /// </para>
    /// <para>
    /// If the dialogue runner is not currently running dialogue at all, this method has no effect.
    /// </para>
    /// </remarks>
    public void RequestNextContent()
    {
        currentContentCancellationSource?.Cancel();
    }

    /// <summary>
    /// Requests that all dialogue presenters stop showing the current line, and
    /// prepare to show the next piece of content.
    /// </summary>
    [Obsolete("This method has been superceded by RequestNextContent and now forwards calls to that")]
    public void RequestNextLine()
    {
        RequestNextContent();
    }

    /// <summary>
    /// Requests that all dialogue presenters speed up their delivery of the current content.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The specific behaviour of what happens when this method is called depends on the implementation of the Dialogue Runner's current dialogue presenters.
    /// </para>
    /// <para>
    /// If the dialogue runner is not currently running dialogue this method has no effect.
    /// </para>
    /// </remarks>
    public void RequestHurryUpContent()
    {
        currentContentHurryUpSource?.Cancel();
    }


    /// <summary>
    /// Requests that all dialogue presenters speed up their delivery of the current option group
    /// </summary>
    [Obsolete("This method has been superceded by RequestHurryUpContent and now forwards calls to that")]
    public void RequestHurryUpOption()
    {
        RequestHurryUpContent();
    }

    // todo : this is the old version of StartDialogue - make sure we haven't lost any godot specific handling from here
    // public async void oldSTartDialogueZZZ(){
    //     if (yarnProject == null)
    //     {
    //         GD.PushError($"Can't start dialogue: no Yarn Project has been configured.", this);
    //         return;
    //     }
    //
    //     if (yarnProject.Program == null)
    //     {
    //         // The Yarn Project asset reference is valid, but it doesn't
    //         // have a program, likely due to a compiler error.
    //         GD.PushError(
    //             $"Can't start dialogue: Yarn Project doesn't contain a valid program (possibly due to errors in the Yarn scripts?)",
    //             this);
    //         return;
    //     }
    //
    //     dialogueCancellationSource?.Dispose();
    //
    //     dialogueCancellationSource = new CancellationTokenSource();
    //     LineProvider.YarnProject = yarnProject;
    //
    //     EnsureCommandDispatcherReady();
    //     Dialogue.SetProgram(yarnProject.Program);
    //     Dialogue.SetNode(nodeName);
    //
    //     EmitSignal(SignalName.onDialogueStart);
    //
    //     var tasks = new List<YarnTask>();
    //     dialoguePresenters ??= [];
    //     foreach (var presenter in dialoguePresenters)
    //     {
    //         if (presenter == null || !IsInstanceValid(presenter))
    //         {
    //             continue;
    //         }
    //
    //         if (presenter is DialoguePresenterBase asyncPresenter)
    //         {
    //             tasks.Add(asyncPresenter.OnDialogueStartedAsync());
    //         }
    //
    //         if (presenter.GetScript().Obj is GDScript)
    //         {
    //             const string gdScriptMethodName = "on_dialogue_start_async";
    //
    //             async Task GDScriptDialogueStart()
    //             {
    //                 if (!presenter.HasMethod(gdScriptMethodName))
    //                 {
    //                     return;
    //                 }
    //
    //                 var returnValue = presenter.Call(gdScriptMethodName);
    //                 if (returnValue.Obj != null &&
    //                     returnValue.As<GodotObject>().GetClass() == "GDScriptFunctionState")
    //                 {
    //                     // callable is from GDScript with await statements
    //                     await ((SceneTree)Engine.GetMainLoop()).ToSignal(returnValue.AsGodotObject(), "completed");
    //                 }
    //             }
    //
    //             tasks.Add(GDScriptDialogueStart());
    //         }
    //     }
    //
    //     await YarnTask.WhenAll(tasks);
    //     if (!IsInstanceValid(this))
    //     {
    //         // dialogue runner may have been deleted while awaiting.
    //         return;
    //     }
    //
    //     Dialogue.Continue();
    // }
    //
    /// <summary>
    /// Requests that all dialogue presenters speed up their delivery of the
    /// current line.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The specific behaviour of what happens when this method is called
    /// depends on the implementation of the Dialogue Runner's current
    /// dialogue presenters.
    /// </para>
    /// <para>
    /// If the dialogue runner is not currently running a line (for example,
    /// if it is running options, or is not running dialogue at all), this
    /// method has no effect.
    /// </para>
    /// </remarks>
    [Obsolete("This method has been superceded by RequestHurryUpContent and now forwards calls to that")]
    public void RequestHurryUpLine()
    {
        RequestHurryUpContent();
    }

    /// <summary>
    /// Find a node by name in the tree starting with the root.
    /// </summary>
    public static Godot.Node FindChild(string name)
    {
        return ((SceneTree)Engine.GetMainLoop()).Root.FindChild(name, true, false);
    }

    public static Godot.Node FindNodeByPath(string path)
    {
        return ((SceneTree)Engine.GetMainLoop()).Root.GetNode(path);
    }

    /// <summary>
    /// Add a command handler using a Callable rather than a C# delegate.
    /// Mostly useful for integrating with GDScript.
    ///
    /// Note that only object methods can be used, you CANNOT pass a GDScript lambda.
    /// 
    /// If the last argument to your handler is a Callable, your command will be
    /// considered an async blocking command. When the work for your command is done,
    /// call the Callable that the DialogueRunner will pass to your handler. Then
    /// the dialogue will continue.
    ///
    /// Callables are only supported as the last argument to your handler for the
    /// purpose of making your command blocking.
    /// </summary>
    /// <param name="commandName">The name of the command.</param>
    /// <param name="handler">The Callable for the <see cref="CommandHandler"/> that
    /// will be invoked when the command is called.</param>
    public void AddCommandHandlerCallable(string commandName, Callable handler)
    {
        // Custom Callables cannot be passed to C#.
        // See: https://github.com/godotengine/godot/issues/76108#issuecomment-1719304017
        // A lambda is a custom callable, so lacks a method to call or any useful info.
        if (!IsInstanceValid(handler.Target) && handler.Delegate == null)
        {
            GD.PushError(
                $"Callable provided to {nameof(AddCommandHandlerCallable)} has no Target nor Delegate. " +
                "Did you pass a lambda? Lambdas cannot be passed to this method.");
            return;
        }

        if (!IsInstanceValid(handler.Target))
        {
            GD.PushError(
                $"Callable provided to {nameof(AddCommandHandlerCallable)} is invalid. " +
                "Could the Node associated with the callable have been freed?");
            return;
        }

        var methodInfo = handler.Target.GetMethodList().Where(dict =>
            dict["name"].AsString().Equals(handler.Method.ToString())).ToList();

        if (methodInfo.Count == 0)
        {
            GD.PushError();
            return;
        }

        var argsCount = methodInfo[0]["args"].AsGodotArray().Count;
        var argTypes = methodInfo[0]["args"].AsGodotArray().ToList()
            .ConvertAll((argDictionary) =>
                (Variant.Type)argDictionary.AsGodotDictionary()["type"].AsInt32());
        var invalidTargetMsg =
            $"Handler node for {commandName} is invalid. Was it freed?";


        async Task GenerateCommandHandler(params Variant[] handlerArgs)
        {
            if (!IsInstanceValid(handler.Target))
            {
                GD.PushError(invalidTargetMsg);
                return;
            }

            var castArgs = CastToExpectedTypes(argTypes, commandName, handlerArgs);

            var returnValue = handler.Call(castArgs.ToArray());
            if (returnValue.Obj != null && returnValue.As<GodotObject>().GetClass() == "GDScriptFunctionState")
            {
                // callable is from GDScript with await statements
                await ((SceneTree)Engine.GetMainLoop()).ToSignal(returnValue.AsGodotObject(), "completed");
            }
        }

        switch (argsCount)
        {
            case 0:
                AddCommandHandler(commandName,
                    async Task () => await GenerateCommandHandler());
                break;
            case 1:
                AddCommandHandler(commandName,
                    async Task (Variant arg0) =>
                        await GenerateCommandHandler(arg0));
                break;
            case 2:
                AddCommandHandler(commandName,
                    async Task (Variant arg0, Variant arg1) =>
                        await GenerateCommandHandler(arg0, arg1));
                break;
            case 3:
                AddCommandHandler(commandName,
                    async Task (Variant arg0, Variant arg1, Variant arg2) =>
                        await GenerateCommandHandler(arg0, arg1, arg2));
                break;
            case 4:
                AddCommandHandler(commandName,
                    async Task (Variant arg0, Variant arg1, Variant arg2,
                            Variant arg3) =>
                        await GenerateCommandHandler(arg0, arg1, arg2, arg3));
                break;
            case 5:
                AddCommandHandler(commandName,
                    async Task (Variant arg0, Variant arg1, Variant arg2,
                            Variant arg3, Variant arg4) =>
                        await GenerateCommandHandler(arg0, arg1, arg2, arg3, arg4));
                break;
            case 6:
                AddCommandHandler(commandName,
                    async Task (Variant arg0, Variant arg1, Variant arg2,
                            Variant arg3, Variant arg4, Variant arg5) =>
                        await GenerateCommandHandler(arg0, arg1, arg2,
                            arg3, arg4, arg5));
                break;
            default:
                GD.PushError($"You have specified a command handler with too " +
                             $"many arguments at {argsCount}. The maximum supported " +
                             $"number of arguments to a command handler is 6.");
                break;
        }
    }

    /// <summary>
    /// Cast a list of arguments from a .yarn script to the type that the handler
    /// expects based on type hinting. Used to cross back over from C# to GDScript
    /// </summary>
    /// <param name="argTypes">List of Variant.Types in order of the arguments
    /// from the caller's command or function handler</param>
    /// <param name="commandOrFunctionName">The name of the function or command
    /// being registered, for error logging purposes</param>
    /// <param name="args">params array of arguments to cast to their expected types</param>
    /// <returns></returns>
    /// <exception cref="Exception"></exception>
    private static Godot.Collections.Array CastToExpectedTypes(List<Variant.Type> argTypes,
        string commandOrFunctionName,
        params Variant[] args)
    {
        var castArgs = new Godot.Collections.Array();
        var argIndex = 0;
        foreach (var arg in args)
        {
            var argType = argTypes[argIndex];
            Variant castArg = argType switch
            {
                Variant.Type.Bool => arg.AsBool(),
                Variant.Type.Int => arg.AsInt32(),
                Variant.Type.Float => arg.AsSingle(),
                Variant.Type.String => arg.AsString(),
                Variant.Type.Callable => arg.AsCallable(),
                // if no type hint is given, assume string type
                Variant.Type.Nil => arg.AsString(),
                _ => throw new ArgumentException($"Type for {arg} is not supported: {argType}"),
            };
            castArgs.Add(castArg);
            if (castArg.Obj == null)
            {
                GD.PushError(
                    $"Argument for the handler for '{commandOrFunctionName}'" +
                    $" at index {argIndex} has unexpected type {argType}");
            }

            argIndex++;
        }

        return castArgs;
    }
}