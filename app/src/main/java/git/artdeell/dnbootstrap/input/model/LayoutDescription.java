package git.artdeell.dnbootstrap.input.model;

import java.util.List;

public class LayoutDescription {
    public static final int AUTO_RUN_DISTANCE_MIN = 145;
    public static final int AUTO_RUN_DISTANCE_MAX = 320;
    public static final int AUTO_RUN_DISTANCE_DEFAULT = 200;

    public int revision;
    public boolean autoAlign = true;
    public float gridPitch;
    public int autoRunDistancePercent = AUTO_RUN_DISTANCE_DEFAULT;
    public float stickPositionX = 0;
    public float stickPositionY = 1;
    public float autoRunAngle = 0;
    public List<ViewCreator> buttonList;
}
