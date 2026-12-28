using System;
using System.Collections.Generic;
using Il2CppMonomiPark.SlimeRancher.Input;
using Il2CppMonomiPark.SlimeRancher.UI;
using Il2CppTMPro;
using MelonLoader;
using UnityEngine;
using UnityEngine.Localization.Components;

namespace AcceleratorThings
{
    // Shared native prompt/input plumbing for modded side buttons. Native UIDetector
    // raycasts its interaction mask (Default, RaycastOnly, GadgetPlacement, Gadget) and
    // drives ShouldShow/Show/Hide.
    // The prompt prefab and input event are borrowed together from a loaded interactable that
    // uses the generic "ActivateUI" prompt; other prompts carry their own unrelated message.
    // An optional text provider replaces the "to activate" post text on the instance.
    internal sealed class SideInteractablePrompt
    {
        private const string NativePromptName = "ActivateUI";
        private const float ResolveRetrySeconds = 2f;

        private static InputEvent nativeInput;
        private static GameObject nativePrompt;

        private static readonly string[] FallbackInputNames = { "interact", "interactinput" };
        private static readonly HashSet<string> loggedWarnings = new HashSet<string>();

        private readonly string logTag;
        private readonly string panelName;
        private readonly Func<bool> canShow;
        private readonly Func<bool> tryOpen;
        private readonly Func<string> promptText;

        private InputEvent inputEvent;
        // Kept as the Il2Cpp delegate instance created at subscribe time so remove_Performed
        // receives the exact same object (a managed Action converts to a new wrapper each time).
        private Il2CppSystem.Action<InputEventData> performedHandler;
        private InputEvent fallbackInput;
        private GameObject promptPrefab;
        private GameObject prompt;
        private float nextResolveTime;

        internal SideInteractablePrompt(
            string logTag,
            string panelName,
            Func<bool> canShow,
            Func<bool> tryOpen,
            Func<string> promptText = null)
        {
            this.logTag = logTag;
            this.panelName = panelName;
            this.canShow = canShow;
            this.tryOpen = tryOpen;
            this.promptText = promptText;
        }

        internal bool ShouldShow()
        {
            try
            {
                return canShow != null && canShow();
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal bool Show()
        {
            try
            {
                if (!ShouldShow())
                    return false;
                if (inputEvent != null && performedHandler != null)
                {
                    CreatePrompt();
                    return true;
                }
                ClearPromptAndInput();
                if (!EnsureInputEvent())
                    return false;

                Il2CppSystem.Action<InputEventData> handler = new Action<InputEventData>(OnInteractPerformed);
                try
                {
                    inputEvent.add_Performed(handler);
                }
                catch (Exception e)
                {
                    WarnOnce("subscribe", "Subscribing to the interaction input failed: " + SharedUtilities.Describe(e));
                    inputEvent = null;
                    return false;
                }
                performedHandler = handler;
                CreatePrompt();
                return true;
            }
            catch (Exception e)
            {
                WarnOnce("show", "ShowInteractionPrompt failed: " + SharedUtilities.Describe(e));
                Hide();
                return false;
            }
        }

        internal void Hide()
        {
            try
            {
                ClearPromptAndInput();
            }
            catch (Exception)
            {
            }
        }

        private void OnInteractPerformed(InputEventData data)
        {
            try
            {
                if (inputEvent == null || performedHandler == null)
                    return;
                if (tryOpen == null || !tryOpen())
                    return;
                // UIDetector does not call Show again while the same target stays selected,
                // so a button that is still usable keeps its prompt and subscription.
                if (ShouldShow())
                    ApplyPromptText(prompt);
                else
                    Hide();
            }
            catch (Exception e)
            {
                WarnOnce("interact", "The " + panelName + " interaction failed: " + SharedUtilities.Describe(e));
            }
        }

        private bool EnsureInputEvent()
        {
            if (nativeInput == null || nativePrompt == null)
            {
                float now = Time.unscaledTime;
                if (now >= nextResolveTime)
                {
                    nextResolveTime = now + ResolveRetrySeconds;
                    ResolvePromptSource();
                }
            }

            if (nativeInput != null && nativePrompt != null)
            {
                inputEvent = nativeInput;
                promptPrefab = nativePrompt;
            }
            else
            {
                inputEvent = fallbackInput;
                promptPrefab = null;
            }
            return inputEvent != null;
        }

        private void ResolvePromptSource()
        {
            try
            {
                BaseUIInteractable[] donors = Resources.FindObjectsOfTypeAll<BaseUIInteractable>();
                for (int i = 0; donors != null && i < donors.Length; i++)
                {
                    if (TryUseDonor(donors[i]))
                        return;
                }
            }
            catch (Exception e)
            {
                WarnOnce("donor", "Scanning native interactables failed: " + SharedUtilities.Describe(e));
            }

            // Without the generic prompt the button still works; showing another prompt's
            // message would be misleading, so none is shown.
            fallbackInput = FindInputEventByName();
            if (fallbackInput == null)
                WarnOnce("input", "No native interaction InputEvent is loaded yet for the " + panelName + " button");
            else
                WarnOnce("prompt-source", "The native " + NativePromptName + " prompt is not loaded; the " + panelName + " button works without a prompt");
        }

        private bool TryUseDonor(BaseUIInteractable donor)
        {
            try
            {
                if (donor == null)
                    return false;
                InputEvent input = donor.interactionInput;
                GameObject prefab = donor.defaultInteractionPrompt;
                if (input == null || prefab == null || prefab.name != NativePromptName)
                    return false;
                nativeInput = input;
                nativePrompt = prefab;
                return true;
            }
            catch (Exception e)
            {
                WarnOnce("donor-item", "Reading a native interactable failed: " + SharedUtilities.Describe(e));
                return false;
            }
        }

        private static InputEvent FindInputEventByName()
        {
            InputEvent[] events = null;
            try
            {
                events = Resources.FindObjectsOfTypeAll<InputEvent>();
            }
            catch (Exception)
            {
                return null;
            }
            if (events == null)
                return null;

            for (int pass = 0; pass < 3; pass++)
            {
                for (int i = 0; i < events.Length; i++)
                {
                    InputEvent candidate = events[i];
                    if (candidate == null)
                        continue;
                    string name;
                    try
                    {
                        name = candidate.name;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    if (string.IsNullOrEmpty(name))
                        continue;
                    string normalized = NormalizeName(name);
                    if (pass == 0)
                    {
                        for (int n = 0; n < FallbackInputNames.Length; n++)
                            if (normalized == FallbackInputNames[n])
                                return candidate;
                    }
                    else if (pass == 1)
                    {
                        if (normalized.Contains("interact") && !normalized.Contains("gadget"))
                            return candidate;
                    }
                    else if (normalized.Contains("interact"))
                    {
                        return candidate;
                    }
                }
            }
            return null;
        }

        private static string NormalizeName(string name)
        {
            return name.Replace(" ", string.Empty).Replace("_", string.Empty).Replace("-", string.Empty).ToLowerInvariant();
        }

        private void CreatePrompt()
        {
            if (prompt != null || promptPrefab == null)
                return;
            try
            {
                prompt = UnityEngine.Object.Instantiate(promptPrefab);
                ApplyPromptText(prompt);
            }
            catch (Exception e)
            {
                prompt = null;
                WarnOnce("prompt", "Creating the native interaction prompt failed: " + SharedUtilities.Describe(e));
            }
        }

        private void ApplyPromptText(GameObject instance)
        {
            if (instance == null || promptText == null)
                return;
            string value = null;
            try
            {
                value = promptText();
            }
            catch (Exception e)
            {
                WarnOnce("prompt-text-value", "Resolving the prompt text failed: " + SharedUtilities.Describe(e));
            }
            if (string.IsNullOrEmpty(value))
                return;

            try
            {
                TMP_Text[] texts = instance.GetComponentsInChildren<TMP_Text>(true);
                if (texts == null || texts.Length == 0)
                    return;
                TMP_Text chosen = null;
                for (int i = 0; i < texts.Length; i++)
                {
                    TMP_Text candidate = texts[i];
                    if (candidate != null && candidate.gameObject != null && candidate.gameObject.name == "PostText")
                    {
                        chosen = candidate;
                        break;
                    }
                }
                if (chosen == null)
                {
                    for (int i = 0; i < texts.Length; i++)
                    {
                        TMP_Text candidate = texts[i];
                        if (candidate == null)
                            continue;
                        string current = null;
                        try
                        {
                            current = candidate.text;
                        }
                        catch (Exception)
                        {
                        }
                        if (!string.IsNullOrEmpty(current) && current != " ")
                        {
                            chosen = candidate;
                            break;
                        }
                    }
                }
                if (chosen == null)
                    chosen = texts[0];
                if (chosen == null)
                    return;

                try
                {
                    LocalizeStringEvent localizer = chosen.GetComponent<LocalizeStringEvent>();
                    if (localizer != null)
                        localizer.enabled = false;
                }
                catch (Exception)
                {
                }
                chosen.text = value;
            }
            catch (Exception e)
            {
                WarnOnce("prompt-text", "Setting the native interaction prompt text failed: " + SharedUtilities.Describe(e));
            }
        }

        private void ClearPromptAndInput()
        {
            InputEvent evt = inputEvent;
            Il2CppSystem.Action<InputEventData> handler = performedHandler;
            inputEvent = null;
            performedHandler = null;
            if (evt != null && handler != null)
            {
                try
                {
                    evt.remove_Performed(handler);
                }
                catch (Exception e)
                {
                    WarnOnce("unsubscribe", "Unsubscribing from the interaction input failed: " + SharedUtilities.Describe(e));
                }
            }

            GameObject activePrompt = prompt;
            prompt = null;
            if (activePrompt != null)
            {
                try
                {
                    UnityEngine.Object.Destroy(activePrompt);
                }
                catch (Exception)
                {
                }
            }
        }

        private void WarnOnce(string key, string message)
        {
            try
            {
                if (!loggedWarnings.Add(logTag + ":" + key))
                    return;
                MelonLogger.Warning("[" + logTag + "] " + message);
            }
            catch (Exception)
            {
            }
        }
    }
}
