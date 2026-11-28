package git.artdeell.dnbootstrap.input.editor;

import android.app.AlertDialog;
import android.app.Dialog;
import android.content.Context;
import android.widget.CheckBox;
import android.widget.SeekBar;
import android.widget.TextView;

import java.util.Locale;

import git.artdeell.dnbootstrap.R;
import git.artdeell.dnbootstrap.MainActivity;
import git.artdeell.dnbootstrap.input.model.LayoutDescription;

public class GlobalSettingsDialog extends PropertyDialog implements SeekBar.OnSeekBarChangeListener {
    private final ControlEditorLayout parent;
    private SeekBar gridPitchSeek;
    private SeekBar autoRunDistanceSeek;
    private CheckBox autoAlignCheck;
    private TextView gridPitchLabel;
    private TextView autoRunDistanceValue;
    private float oldGridPitch;
    public GlobalSettingsDialog(ControlEditorLayout parent) {
        super(R.layout.dialog_global_settings, R.string.grid_layout_global_edit_title);
        this.parent = parent;
    }

    public void show(Context context) {
        createAndShow(context);
        gridPitchSeek.setProgress((int) (oldGridPitch = parent.getGridPitchDp()));
        autoAlignCheck.setChecked(parent.isAutoAlign());
        autoRunDistanceSeek.setProgress(parent.getAutoRunDistancePercent() - LayoutDescription.AUTO_RUN_DISTANCE_MIN);
        updateAutoRunDistanceValue();
    }

    @Override
    protected void inflate(Dialog dialog) {
        autoAlignCheck = dialog.findViewById(R.id.editor_global_auto_align);
        gridPitchSeek = dialog.findViewById(R.id.editor_global_pitch_seek);
        gridPitchLabel = dialog.findViewById(R.id.editor_global_pitch_view);
        gridPitchSeek.setOnSeekBarChangeListener(this);
        autoRunDistanceSeek = dialog.findViewById(R.id.editor_auto_run_distance);
        autoRunDistanceValue = dialog.findViewById(R.id.editor_auto_run_distance_value);
        autoRunDistanceSeek.setMax(LayoutDescription.AUTO_RUN_DISTANCE_MAX - LayoutDescription.AUTO_RUN_DISTANCE_MIN);
        autoRunDistanceSeek.setOnSeekBarChangeListener(this);
        dialog.findViewById(R.id.editor_global_add_button).setOnClickListener(v->{
            hide();
            parent.addButton();
        });
        dialog.findViewById(R.id.editor_global_reset_button).setOnClickListener(v ->
                new AlertDialog.Builder(parent.getContext())
                        .setTitle(R.string.grid_layout_reset)
                        .setMessage(R.string.grid_layout_reset_confirm)
                        .setNegativeButton(android.R.string.cancel, null)
                        .setPositiveButton(android.R.string.ok, (confirm, which) -> {
                            dialog.dismiss();
                            parent.restoreDefaultLayout();
                        })
                        .show());
        dialog.findViewById(R.id.editor_global_update_button).setOnClickListener(v -> {
            hide();
            if (parent.getContext() instanceof MainActivity) {
                ((MainActivity) parent.getContext()).checkAppUpdates();
            }
        });
    }

    @Override
    protected void onExitWithSave() {
        parent.setAutoAlign(autoAlignCheck.isChecked());
        parent.setAutoRunDistancePercent(getAutoRunDistance());
    }

    @Override
    protected void onExitDiscard() {
        parent.setGridPitch(oldGridPitch);
        parent.requestLayout();
    }

    @Override
    public void onProgressChanged(SeekBar seekBar, int i, boolean b) {
        if (seekBar == autoRunDistanceSeek) {
            updateAutoRunDistanceValue();
            return;
        }
        gridPitchLabel.setText(String.format(Locale.ENGLISH, "%d dp", i));
        parent.setGridPitch(i);
        parent.requestLayout();
    }

    private int getAutoRunDistance() {
        return LayoutDescription.AUTO_RUN_DISTANCE_MIN + autoRunDistanceSeek.getProgress();
    }

    private void updateAutoRunDistanceValue() {
        autoRunDistanceValue.setText(autoRunDistanceValue.getResources().getString(
                R.string.grid_layout_percent, getAutoRunDistance()));
    }

    @Override
    public void onStartTrackingTouch(SeekBar seekBar) {

    }

    @Override
    public void onStopTrackingTouch(SeekBar seekBar) {

    }
}
