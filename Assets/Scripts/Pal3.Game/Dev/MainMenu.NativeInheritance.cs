// ------------------------------------------------------------------------
//  Copyright (c) 2026, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ------------------------------------------------------------------------

#if PAL3A
namespace Pal3.Game.Dev
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.IO;
    using Command.Extensions;
    using Core.Command.SceCommands;
    using Engine.Logging;
    using State;
    using UnityEngine;
    using UnityEngine.EventSystems;
    using UnityEngine.InputSystem;
    using UnityEngine.InputSystem.Controls;
    using UnityEngine.UI;

    public sealed partial class MainMenu
    {
        private Action _inheritanceEnter;
        private Transform _inheritancePromptContent;
        private float _inheritancePromptReadyAt;
        private InputAction _inheritanceSpace;
        private Button _inheritanceLoadButton;

        private void CancelInheritancePrompt()
        {
            _inheritanceEnter = null;
            _inheritancePromptContent = null;
            _inheritanceSpace?.Disable();
        }

        private void DisposeInheritanceInput()
        {
            CancelInheritancePrompt();
            _inheritanceSpace?.Dispose();
            _inheritanceSpace = null;
        }

        private void OfferNativeInheritance()
        {
            if (!_gameSettings.Progress.HasFinished)
            {
                BeginNativeNewGame(null);
                return;
            }
            SaveManager.CompletionAvailability available;
            bool backup;
            try
            {
                available = _saveManager.InspectCompletion(out _, out _, out backup);
                if (available == SaveManager.CompletionAvailability.Missing)
                {
                    _gameSettings.Progress.SetGameFinished(false);
                    BeginNativeNewGame(null);
                    return;
                }
            }
            catch (Exception exception) when (IsInheritanceException(exception))
            {
                EngineLogger.LogWarning($"Unable to inspect completion record: {exception.Message}");
                available = SaveManager.CompletionAvailability.Unreadable;
                backup = false;
            }
            if (available == SaveManager.CompletionAvailability.Unreadable)
            {
                NativeConfirm("通关档无法读取，是否不继承开始新的故事？", "不继承开始",
                    ShowNativeTitle, () => BeginNativeNewGame(null));
                return;
            }

            string message = "是否继承通关档中的部分道具、金钱与记录？" + (backup ? "\n将使用可读取的备份通关档。" : string.Empty);
            void Yes()
            {
                _nativeSaveGroup = SaveManager.CompletionSaveSlotIndex / SaveSlotsPerGroup;
                _nativeSelectedSaveSlot = SaveManager.CompletionSaveSlotIndex;
                ShowNativeSaveSlots(NativeSaveMode.Inherit);
            }
            ShowInheritanceChoice(message, "继承通关进度", "不继承", Yes, () => BeginNativeNewGame(null));
        }

        private void ShowInheritanceChoice(string message, string yesLabel, string noLabel, Action yes, Action no)
        {
            NativeConfirm(message, yesLabel, () => SelectInheritanceChoice(no),
                () => SelectInheritanceChoice(yes), cancelText: noLabel, preferConfirm: true);
            _inheritancePromptContent = _nativeView.Content;
            _inheritancePromptReadyAt = Time.realtimeSinceStartup + .6f;
            _inheritanceEnter = () => SelectInheritanceChoice(yes);
            EnableInheritanceSpace();
            PauseInheritanceInput(.6f);
        }

        private void SelectInheritanceChoice(Action action)
        {
            if (!IsOpen || _inheritancePromptContent != _nativeView.Content || Time.realtimeSinceStartup < _inheritancePromptReadyAt)
                return;
            CancelInheritancePrompt();
            action();
            if (IsOpen)
                PauseInheritanceInput(0);
        }

        private bool CanHandleInheritanceInput => IsOpen && !_gameStateManager.IsDebugging &&
            _gameStateManager.GetCurrentState() == GameState.UI && _mainMenuCanvasGroup.interactable &&
            _releaseOriginalSaveReadMenu == null && !SimpleFileBrowser.FileBrowser.IsOpen;

        private bool HandleInheritanceEnter(InputAction.CallbackContext context)
        {
            if (!CanHandleInheritanceInput || context.control is not KeyControl { keyCode: Key.Enter or Key.NumpadEnter })
                return false;
            if (_inheritanceEnter != null && _inheritancePromptContent == _nativeView.Content)
            {
                _inheritanceEnter();
                return true;
            }
            if (_isInInitView && _nativeCurrentSaveMode == NativeSaveMode.Inherit && _nativePage == UI.NativeMenus.NativeMenuPage.Load)
            {
                GameObject selected = _eventSystem.currentSelectedGameObject;
                if (selected != null && selected != _inheritanceLoadButton?.gameObject &&
                    selected.GetComponentInParent<InheritanceRowSelection>() == null)
                    return false;
                LoadSelectedInheritance();
                return true;
            }
            return false;
        }

        private void EnableInheritanceSpace()
        {
            if (_inheritanceSpace == null)
            {
                _inheritanceSpace = new InputAction("Inheritance confirm", InputActionType.Button, "<Keyboard>/space");
                _inheritanceSpace.performed += _ =>
                {
                    if (!CanHandleInheritanceInput)
                        return;
                    if (_inheritanceEnter != null && _inheritancePromptContent == _nativeView.Content)
                        _inheritanceEnter();
                    else if (_isInInitView && _nativeCurrentSaveMode == NativeSaveMode.Inherit &&
                        _nativePage == UI.NativeMenus.NativeMenuPage.Load)
                        LoadSelectedInheritance();
                };
            }
            _inheritanceSpace.Enable();
        }

        private void UpdateInheritanceSelection(int slot)
        {
            _nativeSelectedSaveSlot = slot;
            if (_inheritanceLoadButton == null)
                return;
            bool enabled = CanLoadSelectedInheritance();
            if (_inheritanceLoadButton.interactable == enabled)
                return;
            _inheritanceLoadButton.interactable = enabled;
            _nativeView.RefreshNavigation();
        }

        private sealed class InheritanceRowSelection : MonoBehaviour, ISelectHandler
        {
            internal Action SelectedByKeyboard;

            public void OnSelect(BaseEventData eventData)
            {
                // Keyboard arrows select files; gamepad focus can traverse rows
                // on the way to Load without selecting a different archive.
                if (Keyboard.current?.anyKey.wasPressedThisFrame == true)
                    SelectedByKeyboard?.Invoke();
            }
        }

        private void PauseInheritanceInput(float seconds)
        {
            Transform content = _nativeView.Content;
            GameObject preferred = _eventSystem.currentSelectedGameObject;
            _mainMenuCanvasGroup.interactable = false;
            _eventSystem.SetSelectedGameObject(null);
            Pal3.Instance.StartCoroutine(ResumeInheritanceInput(content, preferred, seconds));
        }

        private IEnumerator ResumeInheritanceInput(Transform content, GameObject preferred, float seconds)
        {
            if (seconds > 0)
                yield return new WaitForSecondsRealtime(seconds);
            else
                yield return null;
            if (!IsOpen || _nativeView.Content != content)
                yield break;
            _mainMenuCanvasGroup.interactable = true;
            if (preferred != null && preferred.activeInHierarchy)
                _eventSystem.SetSelectedGameObject(preferred);
            else
                SelectFirstButtonForEventSystem();
        }

        private void BeginNativeNewGame(NewGameInheritance inheritance)
        {
            Pal3.Instance.Execute(new ResetGameStateCommand());
            // Native initial items precede partial inheritance and filtering.
            _inventory.RestoreInventory(200, new Dictionary<int, int> { [6201] = 3, [6205] = 3 });
            if (inheritance != null)
                _saveManager.ApplyNewGameInheritance(inheritance);
            HideMenu();
            StartNewGame();
        }

        private void ConfirmInheritedSlot(SaveManager.SaveSlotCardData card)
        {
            if (card.Slot != SaveManager.CompletionSaveSlotIndex || !card.CompletionSave || !card.Readable)
                return;
            ShowInheritanceChoice(FormatNativeSlotConfirmSummary(card), "继承并开始", "取消", () =>
                {
                    try
                    {
                        if (_saveManager.TryPrepareInheritance(card.Revision, out var prepared))
                        {
                            BeginNativeNewGame(prepared);
                            return;
                        }
                    }
                    catch (Exception exception) when (IsInheritanceException(exception))
                    {
                        EngineLogger.LogWarning($"Unable to read completion inheritance: {exception.Message}");
                    }
                    NativeMessage("通关继承", "通关档已变化或无法读取，请返回标题重新选择。", ShowNativeTitle);
                }, () => ShowNativeSaveSlots(NativeSaveMode.Inherit));
        }

        private void LoadSelectedInheritance() => ConfirmInheritedSlot(_saveManager.GetSlotCardData(_nativeSelectedSaveSlot));

        private bool CanLoadSelectedInheritance()
        {
            if (_nativeSelectedSaveSlot != SaveManager.CompletionSaveSlotIndex)
                return false;
            var card = _saveManager.GetSlotCardData(_nativeSelectedSaveSlot);
            return card.Readable && card.CompletionSave;
        }

        private static bool IsInheritanceException(Exception exception) => exception is IOException or InvalidDataException or
            UnauthorizedAccessException or ArgumentException or OverflowException or UnityException or PlayerPrefsException;
    }
}
#endif
