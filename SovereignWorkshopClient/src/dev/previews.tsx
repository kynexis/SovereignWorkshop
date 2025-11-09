import {ComponentPreview, Previews} from "@react-buddy/ide-toolbox";
import {PaletteTree} from "./palette";
import {ControlPanel} from "../components/ControlPanel";

const ComponentPreviews = () => {
    return (
        <Previews palette={<PaletteTree/>}>
            <ComponentPreview path="/ControlPanel">
                <ControlPanel/>
            </ComponentPreview>
        </Previews>
    );
};

export default ComponentPreviews;