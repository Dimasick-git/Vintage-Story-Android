package git.artdeell.dnbootstrap.input;

final class MotionDirections {
    private MotionDirections() {}

    static int keys(float x, float y, int previous) {
        return direction(-y, previous, 1) | direction(-x, previous, 2)
                | direction(y, previous, 4) | direction(x, previous, 8);
    }

    private static int direction(float component, int previous, int bit) {
        float threshold = (previous & bit) != 0 ? 0.17f : 0.26f;
        return component >= threshold ? bit : 0;
    }
}
