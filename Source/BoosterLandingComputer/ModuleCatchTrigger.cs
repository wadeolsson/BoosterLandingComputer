using System;
using UnityEngine;

namespace BoosterLandingComputer
{
    // A conditional trigger: fires an action group when something becomes true about an
    // inbound vehicle.
    //
    // This is the missing half of the KAL-1000. The stock controller is a good motion editor
    // and cannot wait for anything -- it plays a fixed timeline from wherever it is triggered.
    // So this part supplies only the timing and leaves the motion where it already works:
    // bind the arms to an action group in the KAL, and let a trigger decide when to pull it.
    //
    // One part is one rule. Several parts are several rules, which is how conditional logic
    // gets built here rather than by inventing a scripting language -- and it means a rule is
    // something a player places, names and sees in the editor alongside everything else.
    public class ModuleCatchTrigger : PartModule
    {
        private enum TriggerCondition
        {
            // Seconds until the vehicle reaches its target point at the current closing rate.
            // The one that arms actually care about: a distance threshold means something
            // different at 5 m/s than at 50.
            TimeToContact,

            // Straight-line distance from the vehicle to its target point.
            Range,

            // How far the vehicle is above its target point.
            Height,

            // The vehicle's speed over the ground.
            Speed,

            // Fires as soon as anything is inbound at all, ignoring the threshold. For work
            // that should start early and takes a while -- swinging arms out to meet a
            // booster that is still minutes away.
            Inbound,

            // Fires once the vehicle has stopped at its catch point and is holding there.
            // Ignores the threshold, because there is nothing left to tune: the booster is
            // parked, and an arm closing on a parked booster cannot be early or late.
            //
            // This is the one to use for closing arms. Every other condition here asks the
            // arms to predict where the booster will be by the time they finish swinging,
            // which is a guess against a descent whose last seconds vary with mass, throttle
            // and the exact moment the braking law catches up. Guess short and the booster
            // flies into closed arms; guess long and it sinks past open ones.
            Holding
        }

        // Which vehicle this rule is about.
        //
        // A tower may be expecting more than one: two side boosters returning to one pad, or a
        // second vehicle holding at a gate while the first is caught. They are told apart by
        // the point each is flying to, so an arm pair that serves catch point 2 watches point
        // 2 and ignores everything else. Left on "any", a rule behaves exactly as it did when
        // there was no choice -- which is what a single-point tower wants.
        [KSPField(isPersistant = true, guiActiveEditor = true, guiName = "Watches")]
        [UI_ChooseOption(options = new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8" },
            display = new[] { "Any inbound vehicle", "Vehicle bound for point 1",
                "Vehicle bound for point 2", "Vehicle bound for point 3",
                "Vehicle bound for point 4", "Vehicle bound for point 5",
                "Vehicle bound for point 6", "Vehicle bound for point 7",
                "Vehicle bound for point 8" })]
        public string watchPoint = "0";

        [KSPField(isPersistant = true, guiActiveEditor = true, guiName = "Fire When Below")]
        [UI_ChooseOption(options = new[] { "Holding", "TimeToContact", "Range", "Height", "Speed",
            "Inbound" },
            display = new[] { "Vehicle is holding at point", "Time to contact (s)", "Range (m)",
                "Height above point (m)", "Ground speed (m/s)", "Anything inbound" })]
        public string condition = "Holding";

        [KSPField(isPersistant = true, guiActiveEditor = true, guiName = "Threshold")]
        [UI_FloatEdit(minValue = 0f, maxValue = 5000f, incrementLarge = 100f,
            incrementSmall = 10f, incrementSlide = 1f, sigFigs = 0)]
        public float threshold = 6f;

        [KSPField(isPersistant = true, guiActiveEditor = true, guiName = "Fires Group")]
        [UI_ChooseOption(options = new[] { "Custom01", "Custom02", "Custom03", "Custom04",
            "Custom05", "Custom06", "Custom07", "Custom08", "Custom09", "Custom10",
            "Gear", "Brakes", "Light", "RCS", "SAS", "Abort" })]
        public string actionGroup = "Custom01";

        // A rule that can fire again is a rule that can chatter. Off by default: most catch
        // sequences want to happen once, and an arm that re-closes because the booster drifted
        // back across a threshold is worse than one that waits to be reset.
        [KSPField(isPersistant = true, guiActiveEditor = true, guiName = "Can Re-fire")]
        [UI_Toggle(enabledText = "Yes", disabledText = "No")]
        public bool canRefire = false;

        // The other half of a hold. A booster parked at a hold point set to wait for release
        // is waiting for exactly this: something on the ground deciding it is ready. Without
        // it a hold can only ever time out, which is a schedule wearing a handshake's clothes.
        [KSPField(isPersistant = true, guiActiveEditor = true, guiName = "Also Clears Hold")]
        [UI_Toggle(enabledText = "Yes", disabledText = "No")]
        public bool releaseHold = false;

        [KSPField(guiActive = true, guiName = "Trigger")]
        public string triggerReadout = "No traffic";

        [KSPField(isPersistant = true)]
        public bool hasFired = false;

        private bool conditionWasTrue;
        private string inboundName = "";

        // Zero means "any", matching CatchNet.AnyPoint. An unparseable value is treated the
        // same way: a rule that cannot read its own setting should still fire on the traffic
        // it can see rather than go silent.
        private int WatchedPoint
        {
            get
            {
                int parsed;
                return int.TryParse(watchPoint, out parsed) ? parsed : CatchNet.AnyPoint;
            }
        }

        private TriggerCondition Condition
        {
            get
            {
                try
                {
                    return (TriggerCondition)Enum.Parse(typeof(TriggerCondition), condition, true);
                }
                catch (ArgumentException)
                {
                    return TriggerCondition.Holding;
                }
            }
        }

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            ConfigureFieldVisibility();
        }

        private void ConfigureFieldVisibility()
        {
            BaseField conditionField = Fields["condition"];
            conditionField.OnValueModified += OnConditionChanged;
            ApplyThresholdVisibility();
        }

        private void OnConditionChanged(object value)
        {
            ApplyThresholdVisibility();
        }

        // "Anything inbound" has nothing to compare against, so its threshold control is
        // hidden rather than left on screen doing nothing.
        private void ApplyThresholdVisibility()
        {
            bool usesThreshold = Condition != TriggerCondition.Inbound
                && Condition != TriggerCondition.Holding;
            Fields["threshold"].guiActiveEditor = usesThreshold;
        }

        [KSPEvent(guiActive = true, guiName = "Reset Trigger")]
        public void ResetTrigger()
        {
            hasFired = false;
            conditionWasTrue = false;
            ScreenMessages.PostScreenMessage("Trigger re-armed.", 4f, ScreenMessageStyle.UPPER_CENTER);
        }

        // Firing the sequence by hand is how a player checks that the arms do what they think
        // before trusting a booster to the result.
        [KSPEvent(guiActive = true, guiName = "Test Fire")]
        public void TestFire()
        {
            Fire("test fire", CatchNet.FindInboundTo(vessel, WatchedPoint));
        }

        private void FixedUpdate()
        {
            if (!HighLogic.LoadedSceneIsFlight || vessel == null) return;
            if (vessel.packed) return;

            ModuleFlightComputer inbound = CatchNet.FindInboundTo(vessel, WatchedPoint);
            if (inbound == null)
            {
                triggerReadout = DescribeSilence();
                conditionWasTrue = false;
                return;
            }

            inboundName = inbound.vessel.vesselName;

            double measured;
            bool satisfied = Evaluate(inbound, out measured);

            UpdateReadout(measured, satisfied);

            // Edge-triggered, not level-triggered: the rule fires on the transition into being
            // true. A level trigger would re-fire every tick for as long as the booster stayed
            // inside the threshold, which for an action group means toggling it fifty times a
            // second.
            if (satisfied && !conditionWasTrue && (!hasFired || canRefire))
            {
                Fire(DescribeCondition(measured), inbound);
            }

            conditionWasTrue = satisfied;
        }

        // Which silence this is. Three of them look identical from the arm's point of view
        // and call for three different responses: wait, go and fix the vehicle's target, or
        // nothing at all because this rule serves a point no one is coming to.
        private string DescribeSilence()
        {
            if (hasFired && !canRefire) return "Fired";

            int watched = WatchedPoint;
            if (CatchNet.TrafficToOtherPoint(vessel, watched))
            {
                return $"Traffic, but not to point {watched}";
            }

            if (CatchNet.TrafficElsewhere(vessel)) return "Not targeting this vessel";
            return "No traffic";
        }

        private bool Evaluate(ModuleFlightComputer inbound, out double measured)
        {
            measured = 0.0;

            if (Condition == TriggerCondition.Inbound) return true;
            if (Condition == TriggerCondition.Holding) return inbound.IsWaitingToBeCaught;

            Vessel vehicle = inbound.vessel;
            Vector3d targetPosition = inbound.ResolvedTargetWorldPosition();
            Vector3d vehiclePosition = vehicle.GetWorldPos3D();
            Vector3d toTarget = targetPosition - vehiclePosition;
            double range = toTarget.magnitude;

            switch (Condition)
            {
                case TriggerCondition.Range:
                    measured = range;
                    return measured <= threshold;

                case TriggerCondition.Height:
                    measured = vehicle.altitude - inbound.targetAltitude;
                    return measured <= threshold;

                case TriggerCondition.Speed:
                    measured = vehicle.srfSpeed;
                    return measured <= threshold;

                case TriggerCondition.TimeToContact:
                    measured = TimeToContact(vehicle, toTarget, range);
                    return measured <= threshold;
            }

            return false;
        }

        // Range over closing rate, where the closing rate is the component of relative velocity
        // along the line to the point -- not raw speed, which counts motion across the approach
        // as though it were motion toward it.
        //
        // Relative, because the thing being approached is not necessarily still: a droneship
        // making way closes the distance itself, and a tower reading absolute speed would
        // mistime by exactly the barge's own velocity.
        private double TimeToContact(Vessel vehicle, Vector3d toTarget, double range)
        {
            if (range < 1e-6) return 0.0;

            Vector3d relativeVelocity = vehicle.srf_velocity - vessel.srf_velocity;
            double closingRate = Vector3d.Dot(relativeVelocity, toTarget / range);

            if (closingRate <= 1e-3) return double.PositiveInfinity;
            return range / closingRate;
        }

        private void UpdateReadout(double measured, bool satisfied)
        {
            string state = hasFired && !canRefire ? "fired" : satisfied ? "firing" : "armed";

            // With more than one vehicle on the way, "armed" alone does not say which one this
            // rule has latched onto, and that is exactly the thing worth checking before
            // trusting two boosters to one tower.
            if (CatchNet.CountInboundTo(vessel) > 1) state += $" ({inboundName})";

            if (Condition == TriggerCondition.Inbound)
            {
                triggerReadout = "Inbound -- " + state;
                return;
            }

            if (Condition == TriggerCondition.Holding)
            {
                triggerReadout = (satisfied ? "Holding -- " : "Not yet holding -- ") + state;
                return;
            }

            string value = double.IsInfinity(measured) ? "--" : measured.ToString("F1");
            triggerReadout = $"{value} / {threshold:F0} -- {state}";
        }

        private void Fire(string because, ModuleFlightComputer inbound)
        {
            KSPActionGroup group;
            if (!TryParseActionGroup(out group))
            {
                ScreenMessages.PostScreenMessage(
                    $"Trigger: '{actionGroup}' is not an action group it can fire.",
                    6f, ScreenMessageStyle.UPPER_CENTER);
                return;
            }

            vessel.ActionGroups.SetGroup(group, true);
            hasFired = true;

            string cleared = "";
            if (releaseHold && inbound != null)
            {
                inbound.ReleaseHold();
                cleared = $", cleared {inbound.vessel.vesselName}";
            }

            ScreenMessages.PostScreenMessage(
                $"{vessel.vesselName}: {actionGroup} fired ({because}){cleared}.",
                5f, ScreenMessageStyle.UPPER_LEFT);
        }

        private bool TryParseActionGroup(out KSPActionGroup group)
        {
            try
            {
                group = (KSPActionGroup)Enum.Parse(typeof(KSPActionGroup), actionGroup, true);
                return true;
            }
            catch (ArgumentException)
            {
                group = KSPActionGroup.None;
                return false;
            }
        }

        private string DescribeCondition(double measured)
        {
            if (Condition == TriggerCondition.Inbound) return "traffic inbound";
            if (Condition == TriggerCondition.Holding) return "vehicle holding at point";
            return $"{Condition} {measured:F1} below {threshold:F0}";
        }

        public override string GetInfo()
        {
            return "Fires an action group when a condition about an inbound vehicle becomes "
                 + "true. Supplies the timing the KAL-1000 cannot: bind the motion to an "
                 + "action group there, and let this decide when to pull it.";
        }
    }
}
