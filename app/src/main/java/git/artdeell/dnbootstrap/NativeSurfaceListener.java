package git.artdeell.dnbootstrap;

import android.view.SurfaceHolder;

import git.artdeell.dnbootstrap.glfw.GLFW;

public class NativeSurfaceListener implements SurfaceHolder.Callback {

    @Override
    public void surfaceChanged(SurfaceHolder surfaceHolder, int i, int i1, int i2) {
        GLFW.nativeSurfaceUpdated();
    }

    @Override
    public void surfaceCreated(SurfaceHolder surfaceHolder) {
        GLFW.nativeSurfaceCreated(surfaceHolder.getSurface());
        setSurfaceGone(false);
    }

    @Override
    public void surfaceDestroyed(SurfaceHolder surfaceHolder) {
        GLFW.nativeSurfaceDestroyed();
        setSurfaceGone(true);
    }

    private static native void setSurfaceGone(boolean gone);
}
