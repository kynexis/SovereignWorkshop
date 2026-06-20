declare module 'react-live2d' {
    import { Component } from 'react';

    interface Live2DModelProps {
        modelSrc: string;
        width?: string | number;
        height?: string | number;
        hitAreas?: Array<{ name: string; onClick: () => void }>;
        expressions?: { [key: string]: string };
        motions?: { [key: string]: { name: string; file: string } };
        ref?: any;
    }

    export class Live2DModel extends Component<Live2DModelProps> {}
}
