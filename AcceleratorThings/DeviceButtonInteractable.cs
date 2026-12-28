using System;
using Il2Cpp;
using UnityEngine;

namespace AcceleratorThings
{
    // Generic injected button target. EntryPoint registers this type with IUIInteractable;
    // native UIDetector raycasts only layers Default, RaycastOnly, GadgetPlacement and Gadget,
    // so the solid button box sits on Layers.RaycastOnly (InteractionLayer) and drives the prompt.
    // It resolves its owning DeviceDirectionFlip from the parent hierarchy at runtime so the
    // prefab clone never depends on prefab-time managed references. Callback Bind supports
    // devices that manage their own switch state (such as the Vaccelerator suction button).
    public class DeviceButtonInteractable : MonoBehaviour
    {
        public DeviceButtonInteractable(IntPtr ptr) : base(ptr) { }

        // Shared by the Accelefilter and Vaccelerator button boxes. RaycastOnly (14) is in the
        // native UIDetector mask and collides with no layers, so the solid box blocks nothing.
        public static readonly int InteractionLayer = Layers.RaycastOnly;

        private DeviceDirectionFlip owner;
        private SideInteractablePrompt prompt;
        private string logTag = "DeviceButton";
        private Func<string> promptText;
        private Func<bool> canShowCallback;
        private Func<bool> requestToggleCallback;
        private string panelName = "direction";

        public void Bind(Func<bool> canShow, Func<bool> requestToggle, string panelName, string tag, Func<string> text)
        {
            owner = null;
            canShowCallback = canShow;
            requestToggleCallback = requestToggle;
            this.panelName = string.IsNullOrEmpty(panelName) ? "direction" : panelName;
            logTag = string.IsNullOrEmpty(tag) ? "DeviceButton" : tag;
            promptText = text;
            ResetPrompt();
        }

        private void ResetPrompt()
        {
            if (prompt != null)
            {
                prompt.Hide();
                prompt = null;
            }
        }

        private bool UsesCallback
        {
            get { return canShowCallback != null || requestToggleCallback != null; }
        }

        private DeviceDirectionFlip Owner
        {
            get
            {
                if (owner == null)
                    owner = GetComponentInParent<DeviceDirectionFlip>();
                return owner;
            }
        }

        private SideInteractablePrompt Prompt
        {
            get
            {
                if (prompt == null)
                {
                    if (UsesCallback)
                    {
                        Func<string> text = promptText ?? (() => ModLocalization.GetSuctionPromptText(false));
                        Func<bool> canShow = canShowCallback ?? (() => false);
                        Func<bool> toggle = requestToggleCallback ?? (() => false);
                        prompt = new SideInteractablePrompt(logTag, panelName, canShow, toggle, text);
                    }
                    else
                    {
                        Func<string> text = promptText ?? ModLocalization.GetReverseDirectionText;
                        prompt = new SideInteractablePrompt(
                            logTag,
                            "direction",
                            () =>
                            {
                                DeviceDirectionFlip flip = Owner;
                                return flip != null && flip.CanShowButton;
                            },
                            () =>
                            {
                                DeviceDirectionFlip flip = Owner;
                                return flip != null && flip.RequestToggle();
                            },
                            text);
                    }
                }
                return prompt;
            }
        }

        public bool ShouldShowInteractionPrompt()
        {
            return Prompt.ShouldShow();
        }

        public bool ShowInteractionPrompt()
        {
            return Prompt.Show();
        }

        public void HideInteractionPrompt()
        {
            Prompt.Hide();
        }

        public void OnDisable()
        {
            if (prompt != null)
                prompt.Hide();
        }

        public void OnDestroy()
        {
            if (prompt != null)
            {
                prompt.Hide();
                prompt = null;
            }
            owner = null;
            promptText = null;
            canShowCallback = null;
            requestToggleCallback = null;
            panelName = "direction";
        }
    }
}
