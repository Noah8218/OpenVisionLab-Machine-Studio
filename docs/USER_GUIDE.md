# Machine Studio user guide

[English README](../README.md) · [한국어 README](../README.ko.md)

## Start with an example

1. Choose **File → Example library (5)… → Automotive · Wheel bearings**. Pick a location for your copy.
2. In **File → Follow along…**, select **Table return**. Leave the NG sample off and choose **Run 1 cycle**.
3. Let the table stop. Choose **View results**. With the default input, expect **1 OK, 0 NG** and a pass in **Table return**.

**Apply changes** updates the working recipe. **Save** writes it to disk.

**Second run, shown below.** Save the [AI-generated bearing PNG](images/bearing-input.png). In **Vision Setup**, select the bearing camera. Choose **Vision · Link → Import image set… → Select files…**, select the PNG and save the recipe. Run one cycle again with the same inspection limits.

## Virtual inspection in motion

![The virtual rotary table carries a wheel bearing to the camera and the exit, then finishes one turn](images/simulation-cycle.gif)

The table moves the part to the camera at 90°, unloads it at 180° and stops at 360°. The sequence finishes normally, but the bearing fails inspection with the imported image (**1 NG**). Open the run record to see why.

*Recorded with virtual equipment in Machine Studio Community 0.3.0. Selected steps with motion at approximately 1.5× speed.*

## Equipment setup

![Wheel bearing station in Device Layout](images/equipment-setup.png)

Find the rotary axis and the camera in **Device Layout**. Locate the load, inspection and discharge positions before running the sequence.

## Process and actions

![Sequence for a single turn of the bearing table](images/process-and-actions.png)

In **Sequence Edit**, find the four 90° moves. Check where the camera fires and where the bearing leaves. The last two moves return the empty fixture.

## Capture and inspection

![Bearing camera and the image acquired during the run](images/capture-and-inspection.png)

After the cycle, open **Vision Setup** and select the bearing camera. Check the image the camera received at the inspection position.

## Simulation

![The rotary table during one simulated cycle](images/simulation.png)

Compare **Completed normally** with the verdict at the top. The axis returned to its start position, but **Table return** also requires an OK product. The exercise reports an unexpected verdict.

## Experiments and data

![Camera variation settings in Run conditions](images/experiments-and-data.png)

Check the camera source under **Run conditions**. Brightness and noise controls are disabled for an imported image set. Compare the original run with the imported image while keeping the sequence and inspection limits fixed.

## Result analysis

![Recorded inspection of one wheel bearing](images/result-analysis.png)

Open **View results → Products** and select the rejected bearing. The explanation below the row shows **1,344.75 mm²** against a **2 mm²** limit. Switch to **Captured images** to review the input. The simulated rule counted dark pixels in the new image. These values cannot establish the size of a physical defect.

## Practice with the Community edition

### Change one camera position

Open the **Conveyor inspection cell** example and save a copy. In **Sequence Edit** select step 05, then **Open axis position settings**.
Change the inspection position from 150 to 152 mm. Check the two values before applying.
The step still targets 150 mm. Select **Update the target of step 05 too**.
Apply the changes and return to the sequence. Verify 152 mm on step 05 and 0 mm on step 08.
Run one cycle. Compare the recorded capture and exit with the original run, then reopen the saved copy without saving the edit to restore the earlier values.

For recipes with multiple axes, use **Build → Multi-axis teaching**. Select **Review path** to compare positions and move targets. Clear **Update linked move targets** to leave the existing step targets unchanged, then review again before applying.

Open **File → Example library (5)…** and save a working copy. Select **File → Follow along…** to open the exercise for the active recipe. Follow the prompts in order. The exercises use the active recipe and simulation results. A satisfied condition advances the exercise. Read the feedback and retry the current step if the condition is unmet.

| Example | What to inspect |
|---|---|
| Parcel dispatch | Force the parcel sensor off, observe the wait alarm, release the fault and restore a normal delivery. |
| Board sorting | Compare the final exit for a normal board and a board with a simulated defect. |
| IC packages | Observe the mark and lead cameras separately. Inject a defect at the lead camera only. |
| Terminal height | Inspect a numeric height map and compare the normal and faulty exit decisions. |
| Wheel bearings | Follow the rotary table through the camera and discharge stations. |

A virtual test defect changes the camera input. Each inspection still applies its configured limits. Images and relative height maps in these exercises are simulation data.

### Sequence and signals

Use the sequence editor to inspect the order and branches. In simulation, expand the step list and watch the current step. Open the timing chart after a recorded cycle to compare transitions. In Live I/O, inspect the state of a virtual input before forcing it, then release the override. A forced signal can prevent the cycle from finishing. Stop the virtual run before editing equipment.

### Compare two runs

Save a run, change one wait time and repeat the same sequence with the same input. Open the two records in run history. Compare the time spent waiting for a signal and the exit recorded for each product. Check the input order before attributing a difference to the edited wait time.

### Local images and replay

Save the recipe before importing images. Import a folder or files in PNG, JPEG, BMP or PGM format. Select a local set, review its image order and labels, and apply it to the camera. A label records expected behavior. The camera determines the result. Clearing a camera assignment leaves its set available for reuse.

The industrial specimen selector accepts a single specimen or random selection by industry. Use a compatible local pack and reconnect its folder on each PC. Cameras assigned the same industry share a specimen for a product. A recorded-order rerun requests those specimens in order using the current camera settings. A changed path or camera assignment can prevent the rerun. Use saved images when exact archived pixels are needed.

### Moving a recipe

Choose **File → Save recipe file or share package…** and select **Share package**. The `.ovmachinepack` file includes the recipe, its revision history and the project images and height maps they reference. Open it with **File → Open recipe file or share package…** and choose a parent folder. Machine Studio verifies the files and opens an editable copy in a new subfolder. Reconnect external sample folders and install any required inspection programs and modules separately.

The recipe and up to 4,095 referenced files may total 1 GiB before compression. The recipe including its revision history is limited to 32 MiB. The separate file manifest is limited to 2 MiB. Keep the original until you have checked the destination. Integrity checks detect altered files but do not prove who created a package.

### Extending the application

Start with the [inspection SDK walkthrough](../examples/InspectionSdk/README.md). It uses a local process and a four-byte image. The demonstration does not connect to a production controller or an external service.
