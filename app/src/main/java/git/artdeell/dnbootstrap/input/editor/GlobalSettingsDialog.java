package git.artdeell.dnbootstrap.input.editor;

import android.app.Dialog;
import android.content.Context;
import android.widget.CheckBox;
import android.widget.SeekBar;
import android.widget.TextView;

import java.util.Locale;

import git.artdeell.dnbootstrap.R;

public class GlobalSettingsDialog extends PropertyDialog implements SeekBar.OnSeekBarChangeListener {
    private final ControlEditorLayout parent;
    private SeekBar gridPitchSeek;
    private CheckBox autoAlignCheck;
    private TextView gridPitchLabel;
    private float oldGridPitch;
    public GlobalSettingsDialog(ControlEditorLayout parent) {
        super(R.layout.dialog_global_settings, R.string.grid_layout_global_edit_title);
        this.parent = parent;
    }

    public void show(Context context) {
        createAndShow(context);
        gridPitchSeek.setProgress((int) (oldGridPitch = parent.getGridPitchDp()));
        autoAlignCheck.setChecked(parent.isAutoAlign());
    }

    @Override
    protected void inflate(Dialog dialog) {
        autoAlignCheck = dialog.findViewById(R.id.editor_global_auto_align);
        gridPitchSeek = dialog.findViewById(R.id.editor_global_pitch_seek);
        gridPitchLabel = dialog.findViewById(R.id.editor_global_pitch_view);
        gridPitchSeek.setOnSeekBarChangeListener(this);
        dialog.findViewById(R.id.editor_global_add_button).setOnClickListener(v->{
            hide();
            parent.addButton();
        });
    }

    @Override
    protected void onExitWithSave() {
        parent.setAutoAlign(autoAlignCheck.isChecked());
    }

    @Override
    protected void onExitDiscard() {
        parent.setGridPitch(oldGridPitch);
        parent.requestLayout();
    }

    @Override
    public void onProgressChanged(SeekBar seekBar, int i, boolean b) {
        gridPitchLabel.setText(String.format(Locale.ENGLISH, "%d dp", i));
        parent.setGridPitch(i);
        parent.requestLayout();
    }

    @Override
    public void onStartTrackingTouch(SeekBar seekBar) {

    }

    @Override
    public void onStopTrackingTouch(SeekBar seekBar) {

    }
}
