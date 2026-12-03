using System.Collections.Generic;
using System.Drawing;
using PowerDial;

sealed partial class SelfTest
{
    static void RefreshChecks()
    {
        // The Overview summary replaced the power-mode card this used to measure. The rule
        // it guards is the same: measuring must not resize the card, or everything under it
        // moves before the caller has decided anything.
        using (OverviewSummaryCard card = new OverviewSummaryCard { Width = 648, Height = 264 })
        using (Bitmap bitmap = new Bitmap(1, 1))
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            card.Add("Power mode", "Power modes").Text = "Battery saver is in use.";
            card.Add("Charge limit", "Settings").Shown = false;
            card.Add("Apps", "Apps").Text = "Busiest: explorer, 2.0 s of processor time in the last 60 s.";
            int resizeEvents = 0;
            card.SizeChanged += (s, e) => resizeEvents++;
            int measured = card.MeasureHeight(graphics);
            Check("measuring the Overview summary does not resize it", measured > 0 && card.Height == 264 && resizeEvents == 0);
            card.Fit();
            Check("the Overview summary fits its shown rows and hides the rest", card.Height == measured &&
                card.Lines[0].Go.Visible && !card.Lines[1].Go.Visible && card.Lines[2].Go.Visible);
        }
        Check("refresh guards block mouse clicks and keyboard actions", RefreshInputGate.IsInteraction(0x201, 0) &&
            RefreshInputGate.IsInteraction(0x202, 0) && RefreshInputGate.IsInteraction(0x100, 0));
        Check("refresh guards allow painting and normal hover", !RefreshInputGate.IsInteraction(0xF, 0) &&
            !RefreshInputGate.IsInteraction(0x200, 0));
        Check("refresh guards block dragging and wheel edits", RefreshInputGate.IsInteraction(0x200, 1) &&
            RefreshInputGate.IsInteraction(0x20A, 0));
        List<Suggestion> a = new List<Suggestion> { new Suggestion { Id = "epp", Target = 80, Current = 20, Info = "why", Kind = FixKind.Setting } };
        List<Suggestion> b = new List<Suggestion> { new Suggestion { Id = "epp", Target = 80, Current = 20, Info = "why", Kind = FixKind.Setting } };
        Check("equivalent scans retain suggestion cards", RefreshState.SameSuggestions(a, b));
        b[0].Target = 90;
        Check("changed fix targets require new action cards", !RefreshState.SameSuggestions(a, b));
        b[0].Target = 80; b[0].OpenUri = "ms-settings:appsfeatures";
        Check("changed destinations refresh action cards", !RefreshState.SameSuggestions(a, b));
        b[0].OpenUri = null; b[0].Info = "new explanation";
        Check("changed explanations refresh suggestion cards", !RefreshState.SameSuggestions(a, b));
        List<Finding> first = new List<Finding> { new Finding { Name = "GPU", Ok = true, Detail = "asleep" } };
        List<Finding> second = new List<Finding> { new Finding { Name = "GPU", Ok = true, Detail = "asleep" } };
        Check("equivalent GPU results retain rows", RefreshState.SameFindings(first, second));
        second[0].Ok = false;
        Check("changed GPU state refreshes rows", !RefreshState.SameFindings(first, second));
    }
}
