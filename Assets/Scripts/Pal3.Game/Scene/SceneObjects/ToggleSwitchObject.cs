// ------------------------------------------------------------------------
//  Copyright (c) 2021-2026, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ------------------------------------------------------------------------

#if PAL3A

namespace Pal3.Game.Scene.SceneObjects
{
    using System.Collections;
    using System.Linq;
    using Command;
    using Command.Extensions;
    using Common;
    using Core.Command;
    using Core.Command.SceCommands;
    using Core.Contract.Constants;
    using Core.Contract.Enums;
    using Core.DataReader.Scn;
    using Core.Primitives;
    using Data;
    using Engine.Animation;
    using Engine.Core.Abstraction;
    using Engine.Coroutine;
    using Engine.Extensions;
    using Rendering.Renderer;

    using Color = Core.Primitives.Color;
    using Quaternion = UnityEngine.Quaternion;

    [ScnSceneObject(SceneObjectType.ToggleSwitch)]
    public sealed class ToggleSwitchObject : SceneObject
    {
        private const float MAX_INTERACTION_DISTANCE = 3f;

        private SceneObjectMeshCollider _meshCollider;

        public ToggleSwitchObject(ScnObjectInfo objectInfo, ScnSceneInfo sceneInfo)
            : base(objectInfo, sceneInfo)
        {
        }

        public override IGameEntity Activate(GameResourceProvider resourceProvider, Color tintColor)
        {
            if (IsActivated) return GetGameEntity();
            IGameEntity sceneObjectGameEntity = base.Activate(resourceProvider, tintColor);

            if (CompletedAnimation() && ModelType == SceneObjectModelType.CvdModel)
            {
                CvdModelRenderer cvdModelRenderer = GetCvdModelRenderer();
                cvdModelRenderer.SetCurrentTime(cvdModelRenderer.GetDefaultAnimationDuration());
            }

            // Add collider to block player
            _meshCollider = sceneObjectGameEntity.AddComponent<SceneObjectMeshCollider>();

            return sceneObjectGameEntity;
        }

        private bool CompletedAnimation()
        {
            var states = Engine.Services.ServiceLocator.Instance.Get<State.SceneStateManager>();
            return states.TryGetSceneObjectStateOverride(SceneInfo.CityName, SceneInfo.SceneName, ObjectInfo.Id, out var saved) &&
                saved.InteractionAnimationCompleted.HasValue
                ? saved.InteractionAnimationCompleted.Value
                : ObjectInfo.SwitchState == 1;
        }

        public override bool IsDirectlyInteractable(float distance)
        {
            return IsActivated &&
                   distance < MAX_INTERACTION_DISTANCE &&
                   ObjectInfo.Times > 0;
        }

        public override bool ShouldGoToCutsceneWhenInteractionStarted() => true;

        public override IEnumerator InteractAsync(InteractionContext ctx)
        {
            // Native touch type 1 only: direct scripts and linked-object interactions are rejected.
            if (!ctx.StartedByPlayer || ctx.InitObjectId != ObjectInfo.Id || ObjectInfo.Times == 0)
                yield break;
            bool success = false;
            yield return ElementMechanismRules.AttemptAsync(this, ctx, value => success = value);
            if (!success)
                yield break;
            if (ObjectInfo.CanOnlyBeTriggeredOnce != 0)
                ElementMechanismRules.CommitSpecialUse(this);
            else if (!IsInteractableBasedOnTimesCount())
                yield break;
            FlipAndSaveSwitchState();

            PlaySfxIfAny();

            if (ModelType == SceneObjectModelType.CvdModel)
            {
                yield return GetCvdModelRenderer().PlayOneTimeAnimationAsync(true);
                Pal3.Instance.Execute(new SceneSaveGlobalObjectAnimationCompletedCommand(SceneInfo.CityName, SceneInfo.SceneName, ObjectInfo.Id, true));
            }
            else if (ModelType == SceneObjectModelType.PolModel && ObjectInfo.Parameters.Skip(3).Any(value => value != 0))
            {
                yield return RotateMechanismAsync();
            }

            // Disable associated effect object if any
            if (ObjectInfo.Times == 0 && ObjectInfo.EffectModelType != 0)
            {
                Pal3.Instance.Execute(new SceneActivateObjectCommand((int)ObjectInfo.EffectModelType, 0));
            }

            bool shouldResetCamera = false;

            // Interact with linked object if any
            if (ObjectInfo.LinkedObjectId != INVALID_SCENE_OBJECT_ID)
            {
                SceneObject linkedObject = ctx.CurrentScene.GetSceneObject(ObjectInfo.LinkedObjectId);
                GameBoxVector3 linkedObjectGameBoxPosition = linkedObject.ObjectInfo.GameBoxPosition;

                shouldResetCamera = true;

                if (!SceneInfo.Is("m06", "2") &&
                    linkedObject.ObjectInfo.Type
                        is not SceneObjectType.LiftingPlatform
                        and not SceneObjectType.MovableCarrier
                        and not SceneObjectType.WaterSurface)
                {
                    yield return MoveCameraToLookAtPointAsync(
                        linkedObjectGameBoxPosition.ToUnityPosition(),
                        ctx.PlayerActorGameEntity.Transform);
                }

                if (ObjectInfo.Parameters[1] == 1)
                {
                    yield return ActivateOrInteractWithObjectIfAnyAsync(ctx, ObjectInfo.LinkedObjectId);
                    yield return ExecuteScriptAndWaitForFinishIfAnyAsync();
                }
                else
                {
                    ExecuteScriptIfAny();
                    if (SceneInfo.Is("m06", "2"))
                    {
                        yield return CoroutineYieldInstruction.WaitForGameSeconds(1);
                    }
                    yield return ActivateOrInteractWithObjectIfAnyAsync(ctx, ObjectInfo.LinkedObjectId);
                }

                yield return CoroutineYieldInstruction.WaitForGameSeconds(1);
            }
            else
            {
                yield return ExecuteScriptAndWaitForFinishIfAnyAsync();
            }

            if (shouldResetCamera)
            {
                ResetCamera();
            }
        }

        private IEnumerator RotateMechanismAsync()
        {
            ITransform target = GetGameEntity().Transform;
            // Euler angle conversion reflects yaw without applying position units or X reflection.
            UnityEngine.Vector3 angles = target.EulerAngles;
            angles.y = -angles.y;
            UnityEngine.Vector3 delta = new(ObjectInfo.Parameters[0], ObjectInfo.Parameters[1], ObjectInfo.Parameters[2]);
            UnityEngine.Vector3 speed = new(ObjectInfo.Parameters[3], ObjectInfo.Parameters[4], ObjectInfo.Parameters[5]);
            float duration = 0;
            for (int axis = 0; axis < 3; axis++)
                if (speed[axis] != 0)
                    duration = UnityEngine.Mathf.Max(duration, UnityEngine.Mathf.Abs(delta[axis] / speed[axis]));
            float elapsed = 0;
            while (elapsed < duration)
            {
                if (Engine.Services.GameTimeProvider.Instance.IsPaused)
                {
                    yield return null;
                    continue;
                }

                UnityEngine.Vector3 value = angles;
                for (int axis = 0; axis < 3; axis++)
                    if (speed[axis] != 0)
                        value[axis] += UnityEngine.Mathf.Sign(delta[axis]) * UnityEngine.Mathf.Min(UnityEngine.Mathf.Abs(delta[axis]), UnityEngine.Mathf.Abs(speed[axis]) * elapsed);
                target.Rotation = new GameBoxVector3(value.x, value.y, value.z).ToUnityQuaternion();
                yield return null;
                elapsed += Engine.Services.GameTimeProvider.Instance.DeltaTime;
            }
            UnityEngine.Vector3 end = angles;
            for (int axis = 0; axis < 3; axis++)
                if (speed[axis] != 0)
                    end[axis] += delta[axis];
            target.Rotation = new GameBoxVector3(end.x, end.y, end.z).ToUnityQuaternion();
            ObjectInfo.GameBoxXRotation = end.x;
            ObjectInfo.GameBoxYRotation = end.y;
            ObjectInfo.GameBoxZRotation = end.z;
            Pal3.Instance.Execute(new SceneSaveGlobalObjectRotationCommand(SceneInfo.CityName, SceneInfo.SceneName, ObjectInfo.Id, end.x, end.y, end.z));
        }

        public override void Deactivate()
        {
            if (_meshCollider != null)
            {
                _meshCollider.Destroy();
                _meshCollider = null;
            }

            base.Deactivate();
        }
    }
}

#endif
