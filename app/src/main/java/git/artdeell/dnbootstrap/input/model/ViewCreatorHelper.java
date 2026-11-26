package git.artdeell.dnbootstrap.input.model;

import com.google.gson.JsonDeserializationContext;
import com.google.gson.JsonDeserializer;
import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import com.google.gson.JsonParseException;
import com.google.gson.JsonSerializationContext;
import com.google.gson.JsonSerializer;

import java.lang.reflect.Type;

public class ViewCreatorHelper implements JsonDeserializer<ViewCreator>, JsonSerializer<ViewCreator> {
    @Override
    public ViewCreator deserialize(JsonElement json, Type typeOfT, JsonDeserializationContext context) throws JsonParseException {
        if (!json.isJsonObject()) throw new JsonParseException("A control must be an object");
        JsonObject jsonObject = json.getAsJsonObject();
        JsonElement typeValue = jsonObject.get("type");
        if (typeValue == null || !typeValue.isJsonPrimitive()) throw new JsonParseException("Missing control type");
        String type = typeValue.getAsString();
        switch (type) {
            case ControlButtonData.TYPE: return context.deserialize(json, ControlButtonData.class);
            default: throw new JsonParseException("Unknown ViewCreator type: "+type);
        }
    }

    @Override
    public JsonElement serialize(ViewCreator src, Type typeOfSrc, JsonSerializationContext context) {
        JsonElement jsonElement = context.serialize(src);
        JsonObject jsonObject = jsonElement.getAsJsonObject();
        jsonObject.addProperty("type", src.getType());
        return jsonObject;
    }
}
